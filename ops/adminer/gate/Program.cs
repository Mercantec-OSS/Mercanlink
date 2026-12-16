using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Yarp.ReverseProxy.Forwarder;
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
builder.Services.AddHttpForwarder();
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
var proxy = app.Services.GetRequiredService<IHttpForwarder>();
using var http = new HttpMessageInvoker(new SocketsHttpHandler
{
    UseCookies = false, AllowAutoRedirect = false, UseProxy = false
});
var js = File.ReadAllText("login.js");
var html = $"""
<!doctype html><html lang="da"><meta charset="utf-8"><title>Mercanlink · Adminer</title>
<body data-issuer="{HtmlEncoder.Default.Encode(issuer)}" data-client="{HtmlEncoder.Default.Encode(client)}">
<p><span id="status">Logger ind med Mercantec Auth…</span><a href="/" hidden>Prøv igen</a></p>
<script src="/auth/login.js"></script></body></html>
""";
app.Use(async (ctx, next) =>
{
    try { await next(); }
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
    if (req.Host.Value != new Uri(origin).Authority) { res.StatusCode = 400; return; }
    if (req.Method != "GET" && req.Method != "HEAD" &&
        (req.Method != "POST" || req.Headers.Origin != origin)) { res.StatusCode = 403; return; }
    var path = req.Path.Value!;
    var ct = ctx.RequestAborted;
    async Task Error(int code, string error)
    {
        res.StatusCode = code;
        await res.WriteAsJsonAsync(new {error}, ct);
    }
    if (!path.StartsWith("/db/", StringComparison.Ordinal))
        res.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self' {issuer}; frame-ancestors 'none'; base-uri 'none'";
    if (path == "/auth/login.js")
    {
        res.ContentType = "text/javascript; charset=utf-8";
        await res.WriteAsync(js);
        return;
    }
    if (path == "/signed-out")
    {
        res.ContentType = "text/html; charset=utf-8";
        await res.WriteAsync("""<html lang="da"><meta charset="utf-8"><title>Logget ud</title><p>Du er logget ud af databaseportalen.</p><a href="/">Log ind med Mercantec Auth</a></html>""");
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
        await res.WriteAsync(html);
        return;
    }
    if (path is "/ui/app.js" or "/ui/style.css")
    {
        res.ContentType = path.EndsWith(".js") ? "text/javascript; charset=utf-8" : "text/css; charset=utf-8";
        await res.SendFileAsync(path[1..],ct);
        return;
    }
    var actor = await directory.Who(ticket, ct);
    if (actor.Sub != ticket.Sub) { res.StatusCode = 403; return; }
    var admin = ticket.Admin && actor.Role.Contains("Admin", StringComparer.Ordinal);
    if (path is "/" or "/admin")
    {
        if (path == "/admin" && !admin) { res.StatusCode = 403; return; }
        res.ContentType = "text/html; charset=utf-8";
        await res.SendFileAsync("ui/index.html",ct);
        return;
    }
    if (path.StartsWith("/api/"))
    {
        if (req.Headers["X-Portal"] != "1" || (path != "/api/me" && !admin))
        { await Error(403,"Ingen adgang."); return; }
        if (path == "/api/me")
        {
            var allowed = grants.List(actor.Sub);
            var all = await catalog.Get(ct);
            await res.WriteAsJsonAsync(new { actor.Name, admin,
                databases = all.Where(t => admin || allowed.Contains((actor.Sub,t.Id))),
                labUnavailable = admin && !all.Any(t => t.Cluster == "lab") },ct);
            return;
        }
        if (path == "/api/users" && req.Method == "GET")
        {
            var term = req.Query["q"].ToString().Trim();
            if (term.Length is < 2 or > 120) { await Error(400,"Skriv mellem 2 og 120 tegn."); return; }
            var users = await directory.Users(ticket,ct);
            await res.WriteAsJsonAsync(users.Where(u => u.Id != actor.Sub &&
                ($"{u.DisplayName} {u.Email}".Contains(term, StringComparison.OrdinalIgnoreCase)
                || u.Id.ToString() == term)).Take(20), ct);
            return;
        }
        if (path == "/api/grants" && req.Method == "GET")
        {
            var rows = grants.List();
            if (rows.Count == 0) { await res.WriteAsJsonAsync(Array.Empty<object>(),ct); return; }
            var users = (await directory.Users(ticket,ct)).ToDictionary(u => u.Id);
            await res.WriteAsJsonAsync(rows.Select(row =>
            {
                var user = users.GetValueOrDefault(row.User);
                return new {databaseId=row.Id,userId=row.User,displayName=user?.DisplayName ?? "Inaktiv bruger",user?.Email};
            }),ct);
            return;
        }
        if (path == "/api/grants" && req.Method == "POST" && req.HasJsonContentType())
        {
            Change? change;
            try { change = await req.ReadFromJsonAsync<Change>(ct); }
            catch (System.Text.Json.JsonException) { change = null; }
            if (change == null || change.UserId == Guid.Empty || actor.Sub == change.UserId ||
                !(await catalog.Get(ct)).Any(t => t.Id == change.DatabaseId))
            { await Error(400,"Ugyldig bruger eller database."); return; }
            if (change.Grant && !(await directory.Users(ticket,ct)).Any(u => u.Id == change.UserId))
            { await Error(400,"Brugeren er ikke aktiv i Mercantec Auth."); return; }
            grants.Update(change, actor.Sub);
            res.StatusCode = 204;
            return;
        }
        res.StatusCode = 404;
        return;
    }
    var match = Regex.Match(path, @"\A/db/([a-z0-9-]+)/\z");
    if (!match.Success) { res.StatusCode = 404; return; }
    var id = match.Groups[1].Value;
    if (!admin && !grants.List(actor.Sub).Contains((actor.Sub,id)))
    { await Error(403,"Du har ikke adgang til databasen."); return; }
    var db = (await catalog.Get(ct)).SingleOrDefault(t => t.Id == id);
    if (db == null) { res.StatusCode = 404; return; }
    // Never trust a client-supplied forwarding or identity header, including PHP aliases.
    foreach (var key in req.Headers.Keys.ToArray())
        if (!new[]{"Host","Accept","Accept-Encoding","Accept-Language","Content-Type","Content-Length","Cookie","Origin","Referer","User-Agent"}
            .Contains(key,StringComparer.OrdinalIgnoreCase)) req.Headers.Remove(key);
    req.Headers.Cookie = string.Join("; ", req.Headers.Cookie.ToString().Split(';')
        .Where(x => x.TrimStart().StartsWith("adminer", StringComparison.Ordinal)));
    req.Headers["X-Portal-Target"] = db.Id;
    req.Headers["X-Portal-Database"] = db.Database;
    req.Headers["X-Portal-Cluster"] = db.Cluster;
    req.Headers["X-Portal-Session"] = sid;
    app.Logger.LogInformation("Adminer {Subject} {Database} {Method}", actor.Sub, db.Id, req.Method);
    await proxy.SendAsync(ctx, "http://127.0.0.1:8081", http);
});
app.Run();
