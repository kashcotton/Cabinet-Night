using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using CabinetNight.Domain;
using CabinetNight.Infra;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;

namespace CabinetNight.Server;

public static partial class WebServer
{
    public const string CookieName = "cn_guest";

    static string RemoteKey(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return ip.ToString();
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public static WebApplication Build(CabinetApp app, bool remote)
    {
        var s = app.Settings;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CabinetNight",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ForwardingLoggerProvider());
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 16 * 1024;
            k.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            k.Limits.MaxRequestHeaderCount = 50;
            k.Limits.MaxRequestLineSize = 4 * 1024;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(75);
            k.Limits.MaxConcurrentConnections = remote ? 256 : 512;
            k.Limits.MaxConcurrentUpgradedConnections = remote ? 64 : 256;
            k.Limits.MinRequestBodyDataRate = new Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate(240, TimeSpan.FromSeconds(5));
            if (remote) k.Listen(IPAddress.Loopback, s.EffectiveRemotePort);
            else k.Listen(IPAddress.Parse(s.LanBind is "*" ? "0.0.0.0" : s.LanBind), s.LanPort);
        });
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostLifetime, NoopLifetime>();
        builder.Services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true;
            o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
            o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
            o.MimeTypes = ["text/html", "text/css", "image/svg+xml", "application/manifest+json"];
        });
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        });

        var web = builder.Build();
        var files = new ManifestEmbeddedFileProvider(Assembly.GetExecutingAssembly(), "wwwroot");

        web.Use(async (ctx, next) =>
        {
            var ip = ctx.Connection.RemoteIpAddress;
            if (remote)
            {
                if (!NetUtil.IsLoopback(ip)) { ctx.Response.StatusCode = 403; return; }
                var cf = ctx.Request.Headers["CF-Connecting-IP"].ToString();
                if (!IPAddress.TryParse(cf, out var cip)) { ctx.Response.StatusCode = 403; return; }
                ctx.Items["client"] = "r:" + RemoteKey(cip);
                if (!RemoteAllowed().IsMatch(ctx.Request.Path.Value ?? "/")) { ctx.Response.StatusCode = 404; return; }
            }
            else
            {
                if (!NetUtil.IsPrivateOrLoopback(ip)) { ctx.Response.StatusCode = 403; return; }
                if (!CabinetApp.IsHostHeaderAllowed(ctx.Request.Host.Value)) { ctx.Response.StatusCode = 421; return; }
                ctx.Items["client"] = "l:" + ip;
            }

            var h = ctx.Response.Headers;
            h.XContentTypeOptions = "nosniff";
            h.XFrameOptions = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; media-src 'self'; style-src 'self' 'unsafe-inline'; " +
                                      "script-src 'self' 'unsafe-inline'; connect-src 'self' ws: wss:; font-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            if (remote) h.StrictTransportSecurity = "max-age=31536000";

            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/api/") || path == "/ws")
            {
                if (!app.Limiter.TryTake("any", Client(ctx))) { await TooMany(ctx); return; }
                if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-CN"] != "1")
                {
                    ctx.Response.StatusCode = 400;
                    await ctx.Response.WriteAsJsonAsync(new { error = "invalid", message = "Missing X-CN header." });
                    return;
                }
                h.CacheControl = "no-store";
            }
            await next();
        });

        web.UseWhen(ctx => !(ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/ws") || ctx.Request.Path.StartsWithSegments("/media")),
            branch => branch.UseResponseCompression());
        web.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        web.MapGet("/", () => Page(files, "index.html"));
        if (!remote) web.MapGet("/host", () => Page(files, "host.html"));
        if (!remote) web.MapGet("/tv", () => app.Settings.TvBoard ? Page(files, "tv.html") : Results.NotFound());
        web.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = files,
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = c.File.Name.EndsWith(".html") ? "no-cache" : "public, max-age=86400",
        });

        Api.Map(web, app, remote);
        return web;
    }

    [GeneratedRegex(@"^(/|/index\.html|/theme\.css|/manifest\.webmanifest|/fonts/[\w.-]+|/brand/[\w.-]+|/media/[0-9a-f]{2}/[0-9a-f]{16}-(wheel|art)\.webp|/ws|/api/(join|me(/name)?|systems|games(/[0-9a-f]{16})?|queue(/\d+(/vote|/join)?)?|scores|session))$")]
    private static partial Regex RemoteAllowed();

    static IResult Page(IFileProvider files, string name)
    {
        var f = files.GetFileInfo(name);
        return f.Exists ? Results.Stream(f.CreateReadStream(), "text/html; charset=utf-8") : Results.NotFound();
    }

    public static string Client(HttpContext ctx) => ctx.Items["client"] as string ?? "unknown";

    public static bool IsRemote(HttpContext ctx) => Client(ctx).StartsWith("r:");

    public static async Task TooMany(HttpContext ctx)
    {
        ctx.Response.StatusCode = 429;
        ctx.Response.Headers.RetryAfter = "5";
        await ctx.Response.WriteAsJsonAsync(new { error = "rate_limited", message = "Slow down a little and try again." });
    }

    sealed class NoopLifetime : Microsoft.Extensions.Hosting.IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    sealed class ForwardingLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => Log.Factory.CreateLogger(categoryName);
        public void Dispose() { }
    }
}
