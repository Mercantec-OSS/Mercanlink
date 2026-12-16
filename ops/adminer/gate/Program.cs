using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Yarp.ReverseProxy.Forwarder;
using System.Security.Claims;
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
    options.Audience = builder.Configuration["AUTH_AUDIENCE"];
    options.MapInboundClaims = false;
    options.TokenValidationParameters.ValidAlgorithms = [SecurityAlgorithms.RsaSha256];
    options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
});
var app = builder.Build();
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
    if (req.Path == "/auth/login.js")
    {
        res.ContentType = "text/javascript; charset=utf-8";
        await res.WriteAsync(js);
        return;
    }
    if (req.Path == "/auth/session" && req.Method == "POST")
    {
        var auth = await ctx.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (!auth.Succeeded || !Guid.TryParse(auth.Principal.FindFirstValue("sub"), out var sub)
            || auth.Properties.ExpiresUtc is not { } expiry) { res.StatusCode = 401; return; }
        foreach (var key in req.Cookies.Keys.Where(k => k.StartsWith("adminer")))
            res.Cookies.Delete(key, new CookieOptions { Path = "/", Secure = true });
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub",sub.ToString())],"Mercantec")),
            new AuthenticationProperties { ExpiresUtc = expiry });
        res.StatusCode = 204;
        return;
    }
    var session = await ctx.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    if (!session.Succeeded || req.Path == "/auth/callback")
    {
        if (req.Method == "POST") { res.StatusCode = 401; return; }
        if (req.Path != "/" && req.Path != "/auth/callback") { res.Redirect("/"); return; }
        res.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'self'; connect-src 'self' {issuer}; frame-ancestors 'none'";
        res.ContentType = "text/html; charset=utf-8";
        await res.WriteAsync(html);
        return;
    }
    if (req.Path != "/") { res.StatusCode = 404; return; }
    req.Headers.Remove("Authorization");
    req.Headers.Cookie = string.Join("; ", req.Headers.Cookie.ToString().Split(';')
        .Where(x => x.TrimStart().StartsWith("adminer", StringComparison.Ordinal)));
    await proxy.SendAsync(ctx, "http://127.0.0.1:8081", http);
});
app.Run();
