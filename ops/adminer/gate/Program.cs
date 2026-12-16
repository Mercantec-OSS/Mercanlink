using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;
using System.Text.RegularExpressions;
using System.Text.Encodings.Web;

var builder = WebApplication.CreateBuilder(args);
var issuer = builder.Configuration["AUTH_ISSUER"]!;
var client = builder.Configuration["AUTH_CLIENT_ID"]!;
var origin = builder.Configuration["PUBLIC_ORIGIN"]!;
const string cookie = "__Host-ml-gate";
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

builder.Services.AddAuthentication().AddCookie(options =>
{
    options.Cookie.Name = cookie;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.HttpOnly = true;
    options.SlidingExpiration = false;
}).AddJwtBearer(options =>
{
    options.Authority = issuer;
    options.SaveToken = true;
    options.Audience = builder.Configuration["AUTH_AUDIENCE"];
    options.MapInboundClaims = false;
    options.TokenValidationParameters.ValidAlgorithms = [SecurityAlgorithms.RsaSha256];
    options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
});
var app = builder.Build();
var catalog = new Catalog(builder.Configuration["ML_DATABASE_HOST"]!, app.Logger);
var grants = new Grants("/state/access.db");
using var sessions = new MemoryCache(new MemoryCacheOptions { SizeLimit = 4096 });
using var directory = new DirectoryClient(issuer);
using var localConnection = new LocalConnection();
using var personal = new PersonalLogins(grants, catalog.Get, app.Logger);
app.Lifetime.ApplicationStarted.Register(() => _ = personal.Run(app.Lifetime.ApplicationStopping));
var js = File.ReadAllText("login.js");
var studioTemplate = File.ReadAllText("ui/index.html");
var darkStudio = studioTemplate.Replace("{{theme}}","dark");
var lightStudio = studioTemplate.Replace("{{theme}}","light");
string LoginHtml(string theme) => $"""
<!doctype html><html lang="da"><meta charset="utf-8"><meta name="color-scheme" content="{theme}"><title>Mercantec Data Studio</title>
<body data-issuer="{HtmlEncoder.Default.Encode(issuer)}" data-client="{HtmlEncoder.Default.Encode(client)}">
<p><span id="status">Logger ind med Mercantec Auth…</span><a href="/" hidden>Prøv igen</a></p>
<script src="/auth/login.js"></script></body></html>
""";
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (OperationCanceledException) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
    {
        ctx.Response.StatusCode = 503;
        await ctx.Response.WriteAsJsonAsync(new {error="Forbindelsen fik timeout. Prøv igen."});
    }
    catch (HttpRequestException ex) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = ex.StatusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => 401,
            System.Net.HttpStatusCode.Forbidden => 403,
            _ => 503
        };
        if (ctx.Response.StatusCode == 401)
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.Response.WriteAsJsonAsync(new {error="Mercantec Auth kunne ikke bekræfte adgangen. Prøv igen."});
    }
});
app.Run(async ctx =>
{
    var req = ctx.Request;
    var res = ctx.Response;
    res.OnStarting(() =>
    {
        res.Headers.CacheControl = "private, no-store";
        res.Headers["Referrer-Policy"] = "same-origin";
        res.Headers["X-Frame-Options"] = "DENY";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        return Task.CompletedTask;
    });
    if (req.Host.Value == builder.Configuration["LEGACY_HOST"] && req.Method is "GET" or "HEAD")
    {
        res.Redirect(origin + "/", permanent: false);
        return;
    }
    if (req.Host.Value != new Uri(origin).Authority) { res.StatusCode = 400; return; }
    if (req.Method != "GET" && req.Method != "HEAD" &&
        (req.Method != "POST" || req.Headers.Origin != origin)) { res.StatusCode = 403; return; }
    var path = req.Path.Value!;
    // Apply the browser preference before first paint. Never emit raw cookie values.
    var light = req.Cookies["__Host-ml-theme"] == "light";
    var scheme = light ? "light" : "dark";
    var ct = ctx.RequestAborted;
    async Task Error(int code, string error)
    {
        res.StatusCode = code;
        await res.WriteAsJsonAsync(new {error}, ct);
    }
    res.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; font-src 'self'; img-src 'self' data:; connect-src 'self' {issuer}; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (path == "/auth/login.js")
    {
        res.ContentType = "text/javascript; charset=utf-8";
        await res.WriteAsync(js);
        return;
    }
    if (path == "/signed-out")
    {
        res.ContentType = "text/html; charset=utf-8";
        await res.WriteAsync($"""<!doctype html><html lang="da"><meta charset="utf-8"><meta name="color-scheme" content="{scheme}"><title>Logget ud</title><p>Du er logget ud af databaseportalen.</p><a href="/">Log ind med Mercantec Auth</a></html>""");
        return;
    }
    var session = await ctx.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    var sid = session.Principal?.FindFirstValue("sid") ?? "";
    if (path == "/auth/logout" && req.Method == "POST")
    {
        sessions.Remove(sid);
        await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        res.Headers["Clear-Site-Data"] = "\"storage\", \"cache\"";
        res.StatusCode = 204;
        return;
    }
    if (path == "/auth/session" && req.Method == "POST")
    {
        var auth = await ctx.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (!auth.Succeeded || !Guid.TryParse(auth.Principal.FindFirstValue("sub"), out var sub)
            || auth.Properties.ExpiresUtc is not { } expiry || expiry <= DateTimeOffset.UtcNow ||
            auth.Properties.GetTokenValue("access_token") is not { } token)
        { res.StatusCode = 401; return; }
        sessions.Remove(sid);
        sid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        sessions.Set(sid, new Ticket(sub,token,auth.Principal.HasClaim("role","Admin")),
            new MemoryCacheEntryOptions { Size = 1, AbsoluteExpiration = expiry });
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sid",sid)],"Mercantec")),
            new AuthenticationProperties { ExpiresUtc = expiry });
        res.StatusCode = 204;
        return;
    }
    if (!sessions.TryGetValue<Ticket>(sid, out var ticket) || ticket == null || path == "/auth/callback")
    {
        if (req.Method == "POST" || path.StartsWith("/api/")) { res.StatusCode = 401; return; }
        if (path is not ("/" or "/admin" or "/auth/callback")) { res.Redirect("/"); return; }
        res.ContentType = "text/html; charset=utf-8";
        await res.WriteAsync(LoginHtml(scheme));
        return;
    }
    if (Regex.IsMatch(path, @"\A/ui/(?:app\.js|app\.css|[a-zA-Z0-9._-]+\.woff2)\z"))
    {
        res.ContentType = Path.GetExtension(path) switch { ".js" => "text/javascript; charset=utf-8", ".woff2" => "font/woff2", _ => "text/css; charset=utf-8" };
        await res.SendFileAsync(path[1..],ct);
        return;
    }
    var actor = await directory.Who(ticket, ct);
    if (actor.Sub != ticket.Sub) { res.StatusCode = 403; return; }
    var admin = ticket.Admin && actor.Role.Contains("Admin", StringComparer.Ordinal);
    await personal.Observe(actor.Sub,admin,ct);
    if (path is "/" or "/admin")
    {
        if (path == "/admin" && !admin) { res.StatusCode = 403; return; }
        res.ContentType = "text/html; charset=utf-8";
        await res.WriteAsync(light ? lightStudio : darkStudio,ct);
        return;
    }
    var databaseRequest = Regex.Match(path, @"\A/api/db/([a-z0-9-]+)/(tree|structure|rows|sql|insert|update|delete|export|import|lab-login|local-login|ca)\z");
    if (databaseRequest.Success)
    {
        var id = databaseRequest.Groups[1].Value;
        var action = databaseRequest.Groups[2].Value;
        if (req.Method != "POST" || req.Headers["X-Portal"] != "1")
        { await Error(403, "Du har ikke adgang til databasen."); return; }
        var target = (await catalog.Get(ct)).SingleOrDefault(t => t.Id == id);
        var level = grants.Effective(actor.Sub,admin).GetValueOrDefault(id);
        if (!admin && level == null) { await Error(403, "Du har ikke adgang til databasen."); return; }
        if (target == null) { await Error(404, "Databasen er ikke tilgængelig."); return; }
        var db = target.Authorize(admin,level);
        if (db == null) { await Error(403, "Du har ikke adgang til databasen."); return; }
        app.Logger.LogInformation("Studio {Subject} {Database} {Operation} Edit={CanEdit}", actor.Sub, db.Id, action, db.CanEdit);
        if (action == "local-login") await personal.Handle(ctx,db,actor.Sub,admin);
        else if (action is "lab-login" or "ca") await localConnection.Handle(ctx, db, ticket, action);
        else if (action is "export" or "import") await Transfer.Handle(ctx, db, action);
        else await Database.Handle(ctx, db, action);
        return;
    }
    if (path.StartsWith("/api/"))
    {
        if (req.Headers["X-Portal"] != "1") { await Error(403,"Ingen adgang."); return; }
        if (MembershipApi.Matches(path))
        {
            await MembershipApi.Handle(ctx,path,admin,ticket,grants,directory,catalog,personal);
            return;
        }
        var readProjects = path == "/api/projects" && req.Method == "GET";
        if (path != "/api/me" && !readProjects && !admin)
        { await Error(403,"Ingen adgang."); return; }
        if (path == "/api/me" || readProjects)
        {
            var all = await catalog.Get(ct);
            var sources = new Dictionary<string,List<TeamSource>>();
            var allowed = grants.Effective(actor.Sub,admin,sources);
            var databases = all.Select(t => t.Authorize(admin,allowed.GetValueOrDefault(t.Id))).OfType<Target>().ToArray();
            var projects = grants.Projects(actor.Sub,admin,databases);
            if (readProjects)
            {
                await res.WriteAsJsonAsync(projects,ct);
                return;
            }
            await res.WriteAsJsonAsync(new { actor.Name, actor.Sub, admin, databases, projects,
                pendingJoins = admin ? grants.PendingJoins().Count : 0,
                projectAssignments = admin ? grants.ProjectAssignments() : [],
                teamAccess = sources.Where(pair => databases.Any(t => t.Id == pair.Key)).ToDictionary(),
                labUnavailable = admin && !all.Any(t => t.Cluster == "lab") },ct);
            return;
        }
        var deleteProject = Regex.Match(path, @"\A/api/projects/([0-9a-fA-F-]{36})/delete\z");
        if (path == "/api/projects" || deleteProject.Success)
        {
            if (!admin) { await Error(403,"Kun administratorer kan ændre projekter."); return; }
            if (req.Method != "POST" || !req.HasJsonContentType())
            { await Error(400,"Forventede POST med JSON."); return; }
            if (req.ContentLength > 1024 * 1024) { await Error(413,"Projektet er for stort."); return; }
            try
            {
                if (deleteProject.Success)
                {
                    if (!Guid.TryParseExact(deleteProject.Groups[1].Value,"D",out var id))
                        throw new ProjectProblem("Ugyldigt projekt.");
                    var deletion = await req.ReadFromJsonAsync<ProjectDeletion>(ct) ?? throw new System.Text.Json.JsonException();
                    await personal.Mutate(() => grants.DeleteProject(id,deletion.Version,actor.Sub),ct);
                    res.StatusCode = 204;
                }
                else
                {
                    var change = await req.ReadFromJsonAsync<ProjectChange>(ct) ?? throw new System.Text.Json.JsonException();
                    var targets = await catalog.Get(ct);
                    Project? saved = null;
                    await personal.Mutate(() => saved = grants.SaveProject(change,actor.Sub,targets),ct);
                    await res.WriteAsJsonAsync(new { saved!.Id, saved.Version },ct);
                }
            }
            catch (ProjectProblem e) { await Error(e.Status,e.Message); }
            catch (LinkProblem e) { await Error(e.Status,e.Message); }
            catch (System.Text.Json.JsonException) { await Error(400,"Ugyldige projektoplysninger."); }
            return;
        }
        if (path == "/api/users" && req.Method == "GET")
        {
            var term = req.Query["q"].ToString().Trim();
            if (term.Length is < 2 or > 120) { await Error(400,"Skriv mellem 2 og 120 tegn."); return; }
            var users = await directory.Users(ticket,ct);
            var includeSelf = req.Query["includeSelf"] == "true";
            await res.WriteAsJsonAsync(users.Where(u => (includeSelf || u.Id != actor.Sub) &&
                ($"{u.DisplayName} {u.Email}".Contains(term, StringComparison.OrdinalIgnoreCase)
                || u.Id.ToString() == term)).Take(20), ct);
            return;
        }
        if (path == "/api/teams" && req.Method == "GET")
        {
            var teams = grants.Teams();
            var users = teams.Any(t => t.MemberIds.Length > 0)
                ? (await directory.Users(ticket,ct)).ToDictionary(u => u.Id)
                : new Dictionary<Guid, DirectoryUser>();
            await res.WriteAsJsonAsync(teams.Select(t => new {
                t.Id, t.Name, t.Version, t.Databases,
                members = t.MemberIds.Select(id => users.GetValueOrDefault(id)
                    ?? new DirectoryUser(id,"Bruger …" + id.ToString("N")[^8..],null,true))
            }),ct);
            return;
        }
        var teamDelete = Regex.Match(path, @"\A/api/teams/([0-9a-fA-F-]{36})/delete\z");
        if (path == "/api/teams" || teamDelete.Success)
        {
            if (req.Method != "POST" || !req.HasJsonContentType())
            { await Error(400,"Forventede POST med JSON."); return; }
            if (req.ContentLength > 1024 * 1024) { await Error(413,"Teamet er for stort."); return; }
            try
            {
                if (teamDelete.Success)
                {
                    if (!Guid.TryParseExact(teamDelete.Groups[1].Value,"D",out var id))
                        throw new TeamProblem("Ugyldigt team.");
                    var deletion = await req.ReadFromJsonAsync<TeamDeletion>(ct) ?? throw new System.Text.Json.JsonException();
                    await personal.Mutate(() => grants.DeleteTeam(id,deletion.Version,actor.Sub),ct);
                    res.StatusCode = 204;
                }
                else
                {
                    var change = await req.ReadFromJsonAsync<TeamChange>(ct) ?? throw new System.Text.Json.JsonException();
                    var activeUsers = (await directory.Users(ticket,ct)).Select(u => u.Id).ToHashSet();
                    var targets = await catalog.Get(ct);
                    Team? team = null;
                    await personal.Mutate(() => team = grants.SaveTeam(change,actor.Sub,activeUsers,targets),ct);
                    await res.WriteAsJsonAsync(new { team!.Id, team.Version },ct);
                }
            }
            catch (TeamProblem e) { await Error(e.Status,e.Message); }
            catch (System.Text.Json.JsonException) { await Error(400,"Ugyldige teamoplysninger."); }
            return;
        }
        if (path == "/api/grants" && req.Method == "GET")
        {
            var rows = grants.List();
            if (rows.Count == 0) { await res.WriteAsJsonAsync(Array.Empty<object>(),ct); return; }
            var users = (await directory.Users(ticket,ct)).ToDictionary(u => u.Id);
            await res.WriteAsJsonAsync(rows.Select(row =>
            {
                var user = users.GetValueOrDefault(row.Key.User);
                return new {databaseId=row.Key.Id,userId=row.Key.User,accessLevel=row.Value,displayName=user?.DisplayName ?? "Inaktiv bruger",user?.Email};
            }),ct);
            return;
        }
        if (path == "/api/grants" && req.Method == "POST" && req.HasJsonContentType())
        {
            Change? change;
            try { change = await req.ReadFromJsonAsync<Change>(ct); }
            catch (System.Text.Json.JsonException) { change = null; }
            if (change == null || !change.ValidFor((await catalog.Get(ct)).SingleOrDefault(t => t.Id == change.DatabaseId),actor.Sub))
            { await Error(400,"Ugyldig bruger, database eller adgangsniveau. Genindlæs siden, og prøv igen."); return; }
            if (change.Grant && change.UserId != actor.Sub && !(await directory.Users(ticket,ct)).Any(u => u.Id == change.UserId))
            { await Error(400,"Brugeren er ikke aktiv i Mercantec Auth."); return; }
            await personal.Mutate(() => grants.Update(change, actor.Sub),ct);
            res.StatusCode = 204;
            return;
        }
        res.StatusCode = 404;
        return;
    }
    res.StatusCode = 404;
});
app.Run();

record ProjectDeletion([property:System.Text.Json.Serialization.JsonRequired] int Version);
