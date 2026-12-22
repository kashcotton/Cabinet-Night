using System.Text.RegularExpressions;
using CabinetNight.Config;
using CabinetNight.Domain;
using CabinetNight.Indexer;

namespace CabinetNight.Server;

public sealed record JoinReq(string? Pin, string? Name);
public sealed record AddReq(string? GameId);
public sealed record ModeReq(string? Mode);
public sealed record ScoreReq(string? GameId, string? Initials, long Score);
public sealed record HostLoginReq(string? HostPin);
public sealed record QueueIdReq(long? QueueId);
public sealed record MoveReq(long QueueId, int ToIndex);
public sealed record ToggleReq(bool Enabled);
public sealed record RemoveGuestReq(bool NewCode);
public sealed record SetupReq(string? Library, string? MediaRoot, bool? TvBoard, bool? CabinetQrPopup, bool? CabinetUpNextPopup, int? RemoteMaxGuests, string? RemoteGuestPerms);
public sealed record PermsReq(string? Perms);
public sealed record RenameReq(string? Name);
public sealed record PopupReq(bool Force);

public static partial class Api
{
    static IResult R(OpResult r) =>
        Results.Json(new { ok = r.Ok, error = r.Error, message = r.Message, data = r.Data }, statusCode: r.HttpStatus);

    static IResult Err(string error, string message, int status) =>
        Results.Json(new { ok = false, error, message }, statusCode: status);

    static IResult NeedJoin() => Err("unauthorized", "Join the room first.", 401);

    [GeneratedRegex(@"^[0-9a-f]{2}/[0-9a-f]{16}-(wheel|art|video)\.(webp|mp4)$")]
    private static partial Regex MediaRx();

    public static void Map(WebApplication web, CabinetApp app, bool remote)
    {
        Guest? Me(HttpContext ctx)
        {
            var g = app.Guests.ByToken(ctx.Request.Cookies[WebServer.CookieName]);
            return g is not null && g.Remote == remote ? g : null;
        }

        void SetCookie(HttpContext ctx, string token) =>
            ctx.Response.Cookies.Append(WebServer.CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = remote,
                Path = "/",
                MaxAge = remote ? TimeSpan.FromHours(12) : TimeSpan.FromHours(20),
            });

        bool Limited(HttpContext ctx, string bucket, Guest? g = null) =>
            !app.Limiter.TryTake(bucket, g?.Id ?? WebServer.Client(ctx));

        web.MapPost("/api/join", async (HttpContext ctx, JoinReq req) =>
        {
            var client = WebServer.Client(ctx);
            if (remote) await Task.Delay(350 + System.Security.Cryptography.RandomNumberGenerator.GetInt32(250), ctx.RequestAborted);
            if (Limited(ctx, "join")) return Err("rate_limited", "Too many join attempts. Wait a minute.", 429);

            if (Me(ctx) is { } existing)
                return Results.Json(new { ok = true, guest = app.Guests.Rename(existing, req.Name) ?? existing });

            if (remote)
            {
                if (!app.RemoteUp) return Err("unavailable", "Remote access is off.", 503);
                if (app.RemoteGlobalFails.IsLocked("all", out var g) || app.RemotePinFails.IsLocked(client, out g))
                    return Err("locked", $"Joining is paused after too many wrong codes. Try again in {Math.Ceiling(g.TotalMinutes)} min.", 429);
                if (!Config.Secrets.FixedTimeEquals(req.Pin ?? "", app.Secrets.RemotePin))
                {
                    if (app.RemotePinFails.Fail(client))
                        app.SecurityAlert("remote-ip", "One device kept entering wrong online codes and has been locked out.");
                    if (app.RemoteGlobalFails.Fail("all"))
                        app.SecurityAlert("remote-global", "Someone is guessing your online code. Online joins are paused for a while. Make a new code or turn online access off if you didn't expect this.");
                    return Err("bad_pin", "That code isn't right. Check the link the host shared.", 401);
                }
                app.RemotePinFails.Success(client);
                if (app.Guests.Count(true) >= app.Settings.RemoteMaxGuests)
                {
                    app.SecurityAlert("remote-full", $"An online guest couldn't join because {app.Settings.RemoteMaxGuests} online guests are already in. Raise the limit in setup if you expected more.");
                    return Err("full", "This party is full for online guests. Ask the host.", 403);
                }
            }
            else
            {
                if (app.LanGlobalFails.IsLocked("all", out var left) || app.LanPinFails.IsLocked(client, out left))
                    return Err("locked", $"Too many wrong PINs. Try again in {Math.Ceiling(left.TotalMinutes)} min.", 429);
                if (!Config.Secrets.FixedTimeEquals(req.Pin ?? "", app.Secrets.RoomPin))
                {
                    await Task.Delay(200, ctx.RequestAborted);
                    app.LanPinFails.Fail(client);
                    if (app.LanGlobalFails.Fail("all"))
                        app.SecurityAlert("lan-global", "Lots of wrong room PINs on your Wi-Fi. New joins are paused for a few minutes.");
                    return Err("bad_pin", "Wrong PIN. It's on the cabinet's join screen.", 401);
                }
                app.LanPinFails.Success(client);
            }

            var (guest, token) = app.Guests.Create(req.Name, remote);
            SetCookie(ctx, token);
            app.Hub.Broadcast("state");
            return Results.Json(new { ok = true, guest });
        });

        web.MapGet("/api/me", (HttpContext ctx) =>
        {
            var g = Me(ctx);
            return Results.Json(new
            {
                joined = g is not null,
                guest = g,
                remote,
                remoteUp = remote ? app.RemoteUp : (bool?)null,
            });
        });

        web.MapPost("/api/me/name", (HttpContext ctx, RenameReq req) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            var updated = app.Guests.Rename(g, req.Name);
            if (updated is null) return Err("invalid", "Pick a name (1 to 16 characters).", 400);
            app.Hub.UpdateGuest(updated);
            app.Hub.Broadcast("state", "queue");
            return Results.Json(new { ok = true, guest = updated });
        });

        web.MapGet("/api/systems", (HttpContext ctx) =>
            Me(ctx) is null ? NeedJoin() : Results.Json(app.Catalog.Systems()));

        web.MapGet("/api/games", (HttpContext ctx, string? q, string? system, int? limit, int? offset) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            if (Limited(ctx, "search", g)) return Err("rate_limited", "Searching too fast.", 429);
            var (items, total) = app.Catalog.Search(q, system, limit ?? 40, offset ?? 0, includeVideo: !remote);
            return Results.Json(new { items, total });
        });

        web.MapGet("/api/games/{id}", (HttpContext ctx, string id) =>
        {
            if (Me(ctx) is null) return NeedJoin();
            var game = app.Catalog.Get(id, includeVideo: !remote);
            return game is null ? Err("not_found", "No such game.", 404) : Results.Json(game);
        });

        web.MapGet("/api/queue", (HttpContext ctx) =>
            Me(ctx) is not { } g ? NeedJoin() : Results.Json(app.Queue.Snapshot(g, includeVideo: !remote)));

        web.MapPost("/api/queue", (HttpContext ctx, AddReq req) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            if (!app.Can(g, "add")) return Err("forbidden", "Online guests can't add games right now.", 403);
            if (string.IsNullOrWhiteSpace(req.GameId)) return Err("invalid", "Pick a game.", 400);
            if (Limited(ctx, "queue_add", g)) return Err("rate_limited", "Easy! Wait a few seconds before adding another.", 429);
            var r = app.Queue.Add(g, req.GameId);
            if (r.Ok) app.Hub.Broadcast("state", "queue", "votes");
            return R(r);
        });

        web.MapDelete("/api/queue/{id:long}", (HttpContext ctx, long id) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            var r = app.Queue.Remove(g, id);
            if (r.Ok) app.Hub.Broadcast("state", "queue", "votes");
            return R(r);
        });

        web.MapPost("/api/queue/{id:long}/vote", (HttpContext ctx, long id) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            if (!app.Can(g, "vote")) return Err("forbidden", "Online guests can't vote right now.", 403);
            if (Limited(ctx, "vote", g)) return Err("rate_limited", "Voting too fast.", 429);
            var r = app.Queue.ToggleVote(g, id);
            if (r.Ok) app.Hub.Broadcast("queue", "votes");
            return R(r);
        });

        web.MapPost("/api/queue/{id:long}/join", (HttpContext ctx, long id) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            if (Limited(ctx, "vote", g)) return Err("rate_limited", "Slow down a little.", 429);
            if (!app.Can(g, "play")) return Err("forbidden", "The host has player slots switched off for online guests.", 403);
            var r = app.Queue.ToggleJoin(g, id);
            if (r.Ok) app.Hub.Broadcast("state", "queue", "votes");
            return R(r);
        });

        web.MapGet("/api/session", (HttpContext ctx) =>
            Me(ctx) is not { } g ? NeedJoin() : Results.Json(app.StatePayload(g, remote)));

        web.MapPost("/api/session/mode", (HttpContext ctx, ModeReq req) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            if (!g.IsHost || remote) return Err("host_only", "Only the host can change the queue mode.", 403);
            if (!AppSettings.TryModeFromWire(req.Mode, out var mode))
                return Err("invalid", "Mode must be democracy, host_lock or round_robin.", 400);
            return R(app.Controller.SetMode(mode));
        });

        web.MapGet("/api/scores", (HttpContext ctx, string? gameId) =>
            Me(ctx) is not { } g ? NeedJoin() : Results.Json(app.ScoresPayload(g, gameId)));

        web.MapPost("/api/scores", (HttpContext ctx, ScoreReq req) =>
        {
            if (Me(ctx) is not { } g) return NeedJoin();
            if (!app.Can(g, "score")) return Err("forbidden", "Score entry is off for online guests.", 403);
            if (Limited(ctx, "score", g)) return Err("rate_limited", "One score at a time, champ.", 429);
            var gameId = req.GameId ?? app.Queue.Snapshot(g, false).NowPlaying?.Game.Id;
            var r = app.Scores.Submit(g, gameId, req.Initials, req.Score);
            if (r.Ok) app.Hub.Broadcast("scores");
            return R(r);
        });

        web.MapGet("/media/{a}/{file}", (HttpContext ctx, string a, string file) =>
        {
            if (Me(ctx) is null && (remote || !DisplayAllowed(ctx, app))) return Results.StatusCode(401);
            var rel = a + "/" + file;
            if (!MediaRx().IsMatch(rel)) return Results.NotFound();
            if (remote && rel.EndsWith(".mp4")) return Results.NotFound();
            var root = Path.GetFullPath(app.Indexer.CacheDir) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, a, file));
            if (!full.StartsWith(root, StringComparison.Ordinal) || !File.Exists(full)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.File(full, rel.EndsWith(".mp4") ? "video/mp4" : "image/webp", enableRangeProcessing: true);
        });

        web.Map("/ws", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            if (Me(ctx) is not { } g) { ctx.Response.StatusCode = 401; return; }
            var origin = ctx.Request.Headers.Origin.ToString();
            if (!string.IsNullOrEmpty(origin) && (!Uri.TryCreate(origin, UriKind.Absolute, out var o) ||
                                                  !string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await app.Hub.RunAsync(ws, g, remote, ctx.RequestAborted);
        });

        if (!remote) MapHost(web, app, Me, SetCookie);
        if (!remote) MapTv(web, app, Me);
    }

    const string DisplayCookie = "cn_display";

    static bool IsLocalScreen(HttpContext ctx) =>
        NetUtil.IsLoopback(ctx.Connection.RemoteIpAddress) &&
        ctx.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1";

    static bool DisplayAllowed(HttpContext ctx, CabinetApp app)
    {
        if (!app.Settings.TvBoard) return false;
        if (IsLocalScreen(ctx)) return true;
        var cookie = ctx.Request.Cookies[DisplayCookie];
        return !string.IsNullOrEmpty(cookie) && Config.Secrets.FixedTimeEquals(cookie, app.Secrets.DisplayKey);
    }

    static void MapTv(WebApplication web, CabinetApp app, Func<HttpContext, Guest?> me)
    {
        web.MapGet("/api/tv", (HttpContext ctx) =>
        {
            if (!app.Settings.TvBoard) return Err("tv_off", "The TV board is turned off. Turn it on in the host console.", 404);
            var client = WebServer.Client(ctx);
            if (!DisplayAllowed(ctx, app) && me(ctx) is not { IsHost: true })
            {
                if (app.LanPinFails.IsLocked("tv:" + client, out var left))
                    return Err("locked", $"Too many wrong TV links. Try again in {Math.Ceiling(left.TotalMinutes)} min.", 429);
                var key = ctx.Request.Headers["X-CN-Display"].ToString();
                if (key.Length == 0 || !Config.Secrets.FixedTimeEquals(key, app.Secrets.DisplayKey))
                {
                    if (key.Length > 0) app.LanPinFails.Fail("tv:" + client);
                    return Err("display_key", "Open the TV link from the host console on this screen.", 401);
                }
                app.LanPinFails.Success("tv:" + client);
                ctx.Response.Cookies.Append(DisplayCookie, key, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/",
                    MaxAge = TimeSpan.FromDays(30),
                });
            }
            return Results.Json(app.TvPayload(), StateHub.Json);
        });
    }

    static void MapHost(WebApplication web, CabinetApp app, Func<HttpContext, Guest?> me, Action<HttpContext, string> setCookie)
    {
        var host = web.MapGroup("/api/host");

        host.MapPost("/login", (HttpContext ctx, HostLoginReq req) =>
        {
            var client = WebServer.Client(ctx);
            var local = NetUtil.IsLoopback(ctx.Connection.RemoteIpAddress) &&
                        ctx.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1";
            if (!local)
            {
                if (app.HostGlobalFails.IsLocked("all", out var left) || app.LanPinFails.IsLocked("host:" + client, out left))
                    return Err("locked", $"Too many wrong host PINs. Try again in {Math.Ceiling(left.TotalMinutes)} min.", 429);
                if (!Config.Secrets.FixedTimeEquals(req.HostPin ?? "", app.Secrets.HostPin))
                {
                    app.LanPinFails.Fail("host:" + client);
                    if (app.HostGlobalFails.Fail("all"))
                        app.SecurityAlert("host-global", "Someone on your Wi-Fi is guessing the host PIN. Host sign-in from phones is paused. Change the host PIN in the plugin settings if this wasn't you.");
                    return Err("bad_pin", "Wrong host PIN.", 401);
                }
                app.LanPinFails.Success("host:" + client);
            }
            var g = me(ctx);
            if (g is null)
            {
                var (created, token) = app.Guests.Create("Host", remote: false);
                setCookie(ctx, token);
                g = created;
            }
            app.Guests.PromoteHost(g);
            g = g with { IsHost = true };
            app.Hub.UpdateGuest(g);
            app.Hub.Broadcast("state");
            return Results.Json(new { ok = true, guest = g });
        });

        IResult? Gate(HttpContext ctx, out Guest g)
        {
            g = me(ctx)!;
            if (g is null) return NeedJoin();
            if (!g.IsHost) return Err("host_only", "Host only.", 403);
            if (!app.Limiter.TryTake("host", g.Id)) return Err("rate_limited", "Too fast.", 429);
            return null;
        }

        host.MapGet("/info", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var j = app.GetJoinInfo();
            return Results.Json(new
            {
                join = j,
                tvUrl = app.TvUrl(),
                qr = new
                {
                    lan = CabinetApp.QrSvg(j.LanUrls[0]),
                    tv = CabinetApp.QrSvg(app.TvUrl()),
                    remote = j.RemoteJoinUrl is null ? null : CabinetApp.QrSvg(j.RemoteJoinUrl),
                },
            });
        });

        host.MapPost("/next", async (HttpContext ctx) => Gate(ctx, out _) ?? R(await app.Controller.CallNextAsync()));
        host.MapPost("/playing", async (HttpContext ctx, QueueIdReq req) => Gate(ctx, out _) ?? R(await app.Controller.ConfirmPlayingAsync(req.QueueId)));
        host.MapPost("/done", async (HttpContext ctx) => Gate(ctx, out _) ?? R(await app.Controller.ConfirmDoneAsync()));
        host.MapPost("/skip/{id:long}", async (HttpContext ctx, long id) => Gate(ctx, out _) ?? R(await app.Controller.SkipAsync(id)));
        host.MapPost("/navigate/{id:long}", async (HttpContext ctx, long id) => Gate(ctx, out _) ?? R(await app.Controller.NavigateAsync(id)));

        host.MapPost("/move", (HttpContext ctx, MoveReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var r = app.Queue.Move(req.QueueId, req.ToIndex);
            if (r.Ok) app.Hub.Broadcast("queue", "votes");
            return R(r);
        });

        host.MapPost("/clear", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var n = app.Queue.Clear();
            app.Hub.Broadcast("state", "queue", "votes");
            return R(OpResult.Success(new { cleared = n }, $"Cleared {n} pick{(n == 1 ? "" : "s")}."));
        });

        host.MapPost("/new-session", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            app.Session.NewSession();
            app.Hub.Broadcast("state", "queue", "votes", "scores");
            return R(OpResult.Success(message: "New night started. The queue is empty; all-time scores are kept."));
        });

        host.MapPost("/remote", async (HttpContext ctx, ToggleReq req) =>
            Gate(ctx, out _) ?? R(await app.SetRemoteAsync(req.Enabled)));

        host.MapPost("/remote/perms", async (HttpContext ctx, PermsReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            if (req.Perms is not ("queue_vote" or "vote" or "scores")) return Err("invalid", "Unknown permission.", 400);
            await app.SavePrefsAsync(new Dictionary<string, string?> { ["remoteGuestPerms"] = req.Perms });
            return R(OpResult.Success(message: "Online guest permissions updated."));
        });

        host.MapPost("/tv", async (HttpContext ctx, ToggleReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            await app.SavePrefsAsync(new Dictionary<string, string?> { ["tvBoard"] = req.Enabled ? "true" : "false" });
            return R(OpResult.Success(message: req.Enabled ? "TV board on." : "TV board off."));
        });

        host.MapPost("/tv/rotate", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            app.Secrets.RotateDisplayKey(app.Settings);
            return R(OpResult.Success(new { url = app.TvUrl() }, "New TV link made. Screens using the old one will ask for the new link."));
        });

        host.MapGet("/guests", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var list = app.Hub.Connected()
                .Where(c => !c.Guest.IsHost)
                .OrderBy(c => c.Guest.Remote).ThenBy(c => c.Guest.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => new { id = c.Guest.Id, name = c.Guest.Name, remote = c.Guest.Remote, tabs = c.Tabs });
            return Results.Json(new { guests = list, remoteMax = app.Settings.RemoteMaxGuests, remoteJoined = app.Guests.Count(true) }, StateHub.Json);
        });

        host.MapPost("/guests/{id}/remove", async (HttpContext ctx, string id, RemoveGuestReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            if (id.Length is 0 or > 64) return Err("invalid", "Unknown guest.", 400);
            var target = app.Hub.Connected().Select(c => c.Guest).FirstOrDefault(g => g.Id == id);
            if (target is { IsHost: true }) return Err("invalid", "You can't remove the host.", 400);
            if (!app.Guests.Revoke(id)) return Err("not_found", "That guest has already left.", 404);
            app.Queue.RemoveGuest(id);
            await app.Hub.CloseGuestAsync(id, "The host removed you from the party.");
            var msg = $"Removed {target?.Name ?? "that guest"}. Their picks, votes and player slots are gone.";
            if (req.NewCode && app.RemoteUp)
            {
                app.RotateRemotePin();
                msg += " The online code changed, so only people you send the new link to can join.";
            }
            app.Hub.Broadcast("state", "queue", "votes");
            return R(OpResult.Success(message: msg));
        });

        host.MapGet("/setup", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var s = app.Settings;
            var extra = app.Indexer.ExtraMediaRoots.SelectMany(r => new[] { r, Directory.GetParent(r)?.FullName ?? r }).ToList();
            return Results.Json(new
            {
                done = app.Setup.Done,
                current = LibraryLocator.Inspect(s.DatabasesDir),
                found = LibraryLocator.FindAll(extraRoots: extra).Take(8).ToList(),
                mediaRoot = s.MediaRoot,
                hyperhqMedia = app.Indexer.ExtraMediaRoots,
                hyperhqConnected = app.HyperHqConnected,
                tvBoard = s.TvBoard,
                cabinetQrPopup = s.CabinetQrPopup,
                cabinetUpNextPopup = s.CabinetUpNextPopup,
                popupSupported = app.Popup.Supported,
                remoteMaxGuests = s.RemoteMaxGuests,
                remoteGuestPerms = AppSettings.PermsToWire(s.RemoteGuestPerms),
            }, StateHub.Json);
        });

        host.MapGet("/setup/browse", (HttpContext ctx, string? path) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            if (path is { Length: > 1024 }) return Err("invalid", "That path is too long.", 400);
            return Results.Json(LibraryLocator.Browse(path), StateHub.Json);
        });

        host.MapPost("/setup/check", async (HttpContext ctx, SetupReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            if (!app.Limiter.TryTake("setup", WebServer.Client(ctx))) return Err("rate_limited", "One check at a time.", 429);
            if (SetupProblem(req, out var lib, out var media) is { } bad) return bad;
            var cov = await Task.Run(() => ArtworkCheck.Run(lib!.DatabasesDir, media, app.Indexer.ExtraMediaRoots, TimeSpan.FromSeconds(8), ctx.RequestAborted));
            return Results.Json(new { library = lib, artwork = cov }, StateHub.Json);
        });

        host.MapPost("/setup", async (HttpContext ctx, SetupReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            if (SetupProblem(req, out var lib, out var media) is { } bad) return bad;
            var prefs = new Dictionary<string, string?>
            {
                ["databasesDir"] = lib!.DatabasesDir,
                ["mediaRoot"] = media,
            };
            if (req.TvBoard is { } tv) prefs["tvBoard"] = tv ? "true" : "false";
            if (req.CabinetQrPopup is { } qr) prefs["cabinetQrPopup"] = qr ? "true" : "false";
            if (req.CabinetUpNextPopup is { } un) prefs["cabinetUpNextPopup"] = un ? "true" : "false";
            if (req.RemoteMaxGuests is { } max) prefs["remoteMaxGuests"] = Math.Clamp(max, 1, 64).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (req.RemoteGuestPerms is "queue_vote" or "vote" or "scores") prefs["remoteGuestPerms"] = req.RemoteGuestPerms;
            var sameLibrary = string.Equals(app.Settings.DatabasesDir, lib.DatabasesDir, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(app.Settings.MediaRoot, media, StringComparison.OrdinalIgnoreCase);
            await app.SavePrefsAsync(prefs, done: true);
            if (sameLibrary) _ = app.Indexer.StartInBackground();
            app.Hub.Broadcast("state");
            return R(OpResult.Success(message: $"All set. Cabinet Night will always use {lib.Root}."));
        });

        static IResult? SetupProblem(SetupReq req, out LibraryInfo? lib, out string media)
        {
            lib = LibraryLocator.Inspect(req.Library);
            media = req.MediaRoot?.Trim() ?? "";
            if (lib is null) return Err("not_hyperspin", "That folder doesn't look like HyperSpin. Pick the folder that has Databases and Media inside it.", 400);
            if (media.Length > 1024 || media.Length > 0 && (!Path.IsPathFullyQualified(media) || !Directory.Exists(media)))
                return Err("bad_media", "That artwork folder doesn't exist.", 400);
            return null;
        }

        host.MapPost("/remote/rotate", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var pin = app.RotateRemotePin();
            return R(OpResult.Success(new { pin }, "New online code issued. Share the new link."));
        });

        host.MapPost("/popup", (HttpContext ctx, PopupReq req) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var why = app.Popup.Show(force: req.Force);
            return why is null
                ? R(OpResult.Success(message: $"Showing the join QR on the cabinet for {app.Settings.CabinetQrSeconds} seconds."))
                : Err("busy", why, 409);
        });

        host.MapPost("/reindex", (HttpContext ctx) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            _ = app.Indexer.StartInBackground();
            return R(OpResult.Success(message: "Re-indexing in the background."));
        });

        host.MapPost("/hints/{id}/dismiss", (HttpContext ctx, string id) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            app.Controller.DismissHint(id);
            return R(OpResult.Success());
        });

        host.MapDelete("/scores/{id:long}", (HttpContext ctx, long id) =>
        {
            if (Gate(ctx, out _) is { } e) return e;
            var ok = app.Scores.Delete(id);
            if (ok) app.Hub.Broadcast("scores");
            return ok ? R(OpResult.Success()) : Err("not_found", "No such score.", 404);
        });
    }
}
