using System.Net;
using CabinetNight.Adapter;
using CabinetNight.Config;
using CabinetNight.Data;
using CabinetNight.Domain;
using CabinetNight.Indexer;
using CabinetNight.Infra;
using CabinetNight.Plugin;
using CabinetNight.Popup;
using CabinetNight.Remote;
using CabinetNight.Server;
using QRCoder;

namespace CabinetNight;

public sealed record JoinInfo(
    IReadOnlyList<string> LanUrls, string Pin, string HostPin,
    bool RemoteEnabled, bool RemoteUp, string? RemoteUrl, string? RemoteJoinUrl, string RemotePin, string RemotePerms, string? RemoteError);

public sealed class CabinetApp : IAsyncDisposable
{
    volatile AppSettings _settings;
    readonly IHyperHqLink? _link;
    readonly ILogger _log;
    readonly SemaphoreSlim _remoteGate = new(1, 1);

    public AppSettings Settings => _settings;
    public Secrets Secrets { get; private set; } = null!;
    public Db Db { get; private set; } = null!;
    public Catalog Catalog { get; private set; } = null!;
    public SessionService Session { get; private set; } = null!;
    public QueueService Queue { get; private set; } = null!;
    public ScoreService Scores { get; private set; } = null!;
    public GuestService Guests { get; private set; } = null!;
    public IndexerService Indexer { get; private set; } = null!;
    public StateHub Hub { get; private set; } = null!;
    public CabinetController Controller { get; private set; } = null!;
    public CabinetPopup Popup { get; private set; } = null!;
    public RateLimiter Limiter { get; } = new();
    public FailTracker LanPinFails { get; } = new(5, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), maxLock: TimeSpan.FromHours(2));
    public FailTracker LanGlobalFails { get; } = new(40, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10), maxLock: TimeSpan.FromHours(1));
    public FailTracker HostGlobalFails { get; } = new(15, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15), maxLock: TimeSpan.FromHours(2));
    public FailTracker RemotePinFails { get; } = new(4, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), maxLock: TimeSpan.FromHours(24));
    public FailTracker RemoteGlobalFails { get; } = new(20, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15), maxLock: TimeSpan.FromHours(4));

    readonly Dictionary<string, long> _lastAlert = new();
    CancellationTokenSource? _remoteAutoOff;

    public void SecurityAlert(string topic, string message)
    {
        var now = Db.Now();
        lock (_lastAlert)
        {
            if (_lastAlert.TryGetValue(topic, out var last) && now - last < 10 * 60_000) return;
            _lastAlert[topic] = now;
        }
        _log.LogWarning("security: {Message}", message);
        Controller?.Alert("security-" + topic, message);
    }

    WebApplication? _lan;
    WebApplication? _remote;
    ITunnelProvider? _tunnel;
    string? _remoteError;

    public bool IsRunning => _lan is not null;
    public bool RemoteUp => _tunnel?.IsRunning == true && _remote is not null;

    AppSettings _plugin;
    public SetupStore Setup { get; private set; }

    public CabinetApp(AppSettings settings, IHyperHqLink? link)
    {
        _plugin = settings;
        Setup = SetupStore.Load(settings.DataDir);
        _settings = Setup.Apply(settings);
        _link = link;
        _log = Log.For("CabinetNight");
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        var s = _settings;
        Directory.CreateDirectory(s.DataDir);

        if (s.Mock)
        {
            var fx = MockFixtures.Ensure(Path.Combine(s.DataDir, "mock-hyperspin"));
            s = _settings = s with
            {
                DatabasesDir = string.IsNullOrWhiteSpace(s.DatabasesDir) ? fx.DatabasesDir : s.DatabasesDir,
                MediaRoot = string.IsNullOrWhiteSpace(s.MediaRoot) ? fx.MediaRoot : s.MediaRoot,
            };
        }

        Secrets = Secrets.Load(s);
        Db = new Db(Path.Combine(s.DataDir, "cabinet-night.db"));
        Catalog = new Catalog(Db);
        Session = new SessionService(Db, () => _settings);
        Queue = new QueueService(Db, Catalog, Session, () => _settings);
        Scores = new ScoreService(Db, Catalog, Session);
        Guests = new GuestService(Db);
        Hub = new StateHub(Log.For("Hub")) { Build = BuildPayload };
        Indexer = new IndexerService(Db, () => _settings, Log.For("Indexer"));
        Indexer.Changed += () => Hub.Broadcast("state");

        Controller = new CabinetController(CreateAdapter(s), Queue, Session, Catalog, Hub, () => _settings, Log.For("Controller"));
        _log.LogInformation("Adapter: {Adapter}", Controller.Adapter.Name);

        Popup = new CabinetPopup(() => _settings, IsGameRunning, () =>
        {
            var j = GetJoinInfo();
            return (j.LanUrls[0], j.Pin);
        }, Log.For("Popup"));
        Controller.QueueRanDry += () => Popup.Show("Queue's empty. Scan to pick!");
        Controller.GameCalled += (row, game) => Popup.ShowUpNext(game.Title, game.System, Queue.PlayerNames(row));

        Indexer.ExtraMediaRoots = StoredMediaRoots();
        if (s.IndexOnStart || Db.Long("SELECT COUNT(*) FROM games") == 0) _ = Indexer.StartInBackground();

        _lan = WebServer.Build(this, remote: false);
        await _lan.StartAsync(ct);
        _log.LogInformation("LAN server listening on {Bind}:{Port}", s.LanBind, s.LanPort);

        if (s.RemoteAccess) _ = SetRemoteAsync(true);

        WriteJoinQr();
        await AnnounceAsync();
        _ = DiscoverMediaFoldersAsync();

        if (s.CabinetQrOnStart && Popup.Supported)
            _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => Popup.Show());
    }

    public bool HyperHqConnected => _link?.IsConnected == true;

    public bool IsGameRunning() =>
        Queue.ActiveRows().Any(r => r.Status == "playing")
        || Controller.Adapter is HyperHqEventAdapter { CabinetReportsRunning: true };

    IHyperSpinAdapter CreateAdapter(AppSettings s)
    {
        var kind = s.Adapter;
        if (kind == AdapterKind.Auto) kind = s.Mock ? AdapterKind.Mock : AdapterKind.Manual;
        return kind switch
        {
            AdapterKind.Mock => new MockAdapter(Log.For("MockAdapter"), s.MockSessionSeconds),
            _ when _link is not null => new HyperHqEventAdapter(_link, () => _settings, Log.For("HyperHqAdapter")),
            _ => new ManualHandoffAdapter(Log.For("ManualAdapter")),
        };
    }

    public async Task SavePrefsAsync(IReadOnlyDictionary<string, string?> prefs, bool? done = null)
    {
        Setup.Save(_plugin, prefs, done);
        await ApplySettingsAsync(_plugin, keepRemote: true);
    }

    public async Task ApplySettingsAsync(AppSettings plugin, bool keepRemote = false)
    {
        if (plugin.DataDir != _plugin.DataDir) Setup = SetupStore.Load(plugin.DataDir);
        _plugin = plugin;
        var next = Setup.Apply(plugin);
        if (keepRemote) next = next with { RemoteAccess = _settings.RemoteAccess };
        var cur = _settings;
        if (next.Mock) next = next with { DatabasesDir = cur.DatabasesDir, MediaRoot = cur.MediaRoot };
        var restart = next.LanPort != cur.LanPort || next.LanBind != cur.LanBind || next.DataDir != cur.DataDir
                      || next.Adapter != cur.Adapter || next.Mock != cur.Mock || next.EffectiveRemotePort != cur.EffectiveRemotePort
                      || next.RoomPin != cur.RoomPin || next.HostPin != cur.HostPin || next.RemotePin != cur.RemotePin;
        if (restart)
        {
            _log.LogInformation("Settings changed: restarting servers");
            await StopAsync();
            _settings = next;
            await StartAsync();
            return;
        }
        _settings = next;
        if (next.DatabasesDir != cur.DatabasesDir || next.MediaRoot != cur.MediaRoot || next.VideoPreviews != cur.VideoPreviews)
            _ = Indexer.StartInBackground();
        if (next.RemoteAccess != cur.RemoteAccess) await SetRemoteAsync(next.RemoteAccess);
        if (next.RemoteGuestPerms != cur.RemoteGuestPerms) Hub.Broadcast("state");
        if (next.CabinetQrPopup != cur.CabinetQrPopup || next.TvBoard != cur.TvBoard) WriteJoinQr();
        Hub.Broadcast("state", "queue", "votes");
    }

    public async Task<OpResult> SetRemoteAsync(bool on)
    {
        await _remoteGate.WaitAsync();
        try
        {
            _settings = _settings with { RemoteAccess = on };
            if (!on)
            {
                await StopRemoteAsync();
                _remoteError = null;
                Hub.Broadcast("state");
                return OpResult.Success(message: "Remote access is off. Remote guests were signed out.");
            }
            if (RemoteUp) return OpResult.Success(message: "Remote access is already on.");

            _remoteError = null;
            if (string.IsNullOrWhiteSpace(_settings.RemotePin)) Secrets.RotateRemotePin(_settings);
            RemotePinFails.Reset();
            RemoteGlobalFails.Reset();
            try
            {
                _remote = WebServer.Build(this, remote: true);
                await _remote.StartAsync();
                var t = new CloudflaredTunnel(_settings.CloudflaredPath, Log.For("Tunnel"));
                t.Changed += () => { Hub.Broadcast("state"); WriteJoinQr(); _ = AnnounceAsync(); };
                _tunnel = t;
                Hub.Broadcast("state");
                var url = await t.StartAsync(_settings.EffectiveRemotePort, CancellationToken.None);
                ScheduleRemoteAutoOff();
                WriteJoinQr();
                await AnnounceAsync();
                Hub.Broadcast("state");
                return OpResult.Success(new { url }, "Remote link is live.");
            }
            catch (Exception ex)
            {
                _log.LogWarning("Remote access failed: {Msg}", ex.Message);
                _remoteError = ex.Message;
                await StopRemoteAsync(revoke: false);
                Hub.Broadcast("state");
                return OpResult.Fail("busy", "Couldn't start remote access: " + ex.Message);
            }
        }
        finally { _remoteGate.Release(); }
    }

    void ScheduleRemoteAutoOff()
    {
        _remoteAutoOff?.Cancel();
        var hours = _settings.RemoteAutoOffHours;
        if (hours <= 0) return;
        var cts = _remoteAutoOff = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromHours(hours), cts.Token).ContinueWith(async t =>
        {
            if (t.IsCanceled) return;
            await SetRemoteAsync(false);
            Controller.Alert("remote-auto-off", $"Online access turned itself off after {hours} hours. Turn it back on for a new link.");
        }, TaskScheduler.Default);
    }

    async Task StopRemoteAsync(bool revoke = true)
    {
        _remoteAutoOff?.Cancel();
        _remoteAutoOff = null;
        if (_tunnel is not null) { await _tunnel.DisposeAsync(); _tunnel = null; }
        if (_remote is not null)
        {
            await Hub.CloseAllAsync(remoteOnly: true, "Remote access was turned off by the host.");
            try { await _remote.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
            await _remote.DisposeAsync();
            _remote = null;
        }
        if (revoke && Guests is not null) Guests.RevokeAllRemote();
    }

    public string RotateRemotePin()
    {
        var pin = Secrets.RotateRemotePin(_settings);
        RemoteGlobalFails.Reset();
        RemotePinFails.Reset();
        Guests.RevokeAllRemote();
        _ = Hub.CloseAllAsync(remoteOnly: true, "The host made a new online code. Ask them for the new link.");
        WriteJoinQr();
        Hub.Broadcast("state");
        return pin;
    }

    public JoinInfo GetJoinInfo()
    {
        var s = _settings;
        var ips = s.LanBind is "0.0.0.0" or "::" or "*"
            ? NetUtil.LanAddresses().Select(i => i.ToString()).ToList()
            : [s.LanBind];
        if (ips.Count == 0) ips.Add("localhost");
        var urls = ips.Select(ip => $"http://{ip}:{s.LanPort}/#pin={Secrets.RoomPin}").ToList();
        var remoteUrl = _tunnel?.PublicUrl;
        return new JoinInfo(urls, Secrets.RoomPin, Secrets.HostPin, s.RemoteAccess, RemoteUp, remoteUrl,
            remoteUrl is null ? null : $"{remoteUrl}/#code={Secrets.RemotePin}", Secrets.RemotePin,
            AppSettings.PermsToWire(s.RemoteGuestPerms), _remoteError);
    }

    (string Text, string Svg)? _qrCache;

    public string CachedQrSvg(string text)
    {
        if (_qrCache is { } c && c.Text == text) return c.Svg;
        var svg = QrSvg(text);
        _qrCache = (text, svg);
        return svg;
    }

    public string TvUrl()
    {
        var baseUrl = GetJoinInfo().LanUrls[0].Split('#')[0].TrimEnd('/');
        return $"{baseUrl}/tv#key={Secrets.DisplayKey}";
    }

    public object TvPayload()
    {
        var join = GetJoinInfo();
        var snap = Queue.Snapshot(null, includeVideo: false);
        var focus = snap.NowPlaying?.Game ?? snap.Ready?.Game;
        return new
        {
            join = new { url = join.LanUrls[0], pin = join.Pin, qr = CachedQrSvg(join.LanUrls[0]) },
            mode = AppSettings.ModeToWire(Session.Mode),
            nowPlaying = snap.NowPlaying,
            ready = snap.Ready,
            upcoming = snap.Upcoming.Take(6),
            upcomingCount = snap.Upcoming.Count,
            scores = new
            {
                game = focus,
                top = focus is null ? [] : Scores.TopForGame(focus.Id, null, 5),
                recent = Scores.RecentTonight(null, 6),
            },
            guests = Hub.Count(),
        };
    }

    public static string QrSvg(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(8, "#0A0915", "#FAFAFF", drawQuietZones: true);
    }

    public static string QrAscii(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.L);
        return new AsciiQRCode(data).GetGraphicSmall();
    }

    void WriteJoinQr()
    {
        try
        {
            var info = GetJoinInfo();
            using var gen = new QRCodeGenerator();
            using (var d = gen.CreateQrCode(info.LanUrls[0], QRCodeGenerator.ECCLevel.M))
                File.WriteAllBytes(Path.Combine(_settings.DataDir, "join-qr.png"), new PngByteQRCode(d).GetGraphic(12));
            var remotePng = Path.Combine(_settings.DataDir, "join-qr-remote.png");
            if (info.RemoteJoinUrl is not null)
            {
                using var d = gen.CreateQrCode(info.RemoteJoinUrl, QRCodeGenerator.ECCLevel.M);
                File.WriteAllBytes(remotePng, new PngByteQRCode(d).GetGraphic(12));
            }
            else if (File.Exists(remotePng)) File.Delete(remotePng);
        }
        catch (Exception ex) { _log.LogDebug("join QR write failed: {Msg}", ex.Message); }
    }

    public string JoinMessage()
    {
        var j = GetJoinInfo();
        var msg = $"Join at {j.LanUrls[0].Split('#')[0]} with PIN {j.Pin}";
        if (!Setup.Done) msg = $"Finish setup at {j.LanUrls[0].Split('#')[0].TrimEnd('/')}/host (host PIN {j.HostPin}). " + msg;
        if (j.RemoteUp) msg += $" | Online: {j.RemoteUrl} code {j.RemotePin}";
        return msg;
    }

    async Task AnnounceAsync()
    {
        if (_link is null || !_link.IsConnected) return;
        try { await _link.StatusUpdateAsync("ready", JoinMessage()); } catch { }
    }

    public async Task NotifyLinkReadyAsync()
    {
        await AnnounceAsync();
        await DiscoverMediaFoldersAsync();
    }

    IReadOnlyList<string> StoredMediaRoots()
    {
        try
        {
            var raw = Db.Get("hyperhq_media_roots");
            return raw is null ? [] : System.Text.Json.JsonSerializer.Deserialize<List<string>>(raw)?.Where(Directory.Exists).ToList() ?? [];
        }
        catch { return []; }
    }

    async Task DiscoverMediaFoldersAsync()
    {
        if (_link is null || !_link.IsConnected || Indexer is null) return;
        try
        {
            var res = await _link.RequestDataAsync("getMediaFolders", new { });
            if (!res.Success) { _log.LogInformation("HyperHQ getMediaFolders: {Err}", res.Error ?? "no data"); return; }
            var roots = MediaScan.RootsFrom(res);
            if (roots.Count == 0) return;
            var current = Indexer.ExtraMediaRoots;
            if (current.Count == roots.Count && current.All(r => roots.Contains(r, StringComparer.OrdinalIgnoreCase))) return;
            Indexer.ExtraMediaRoots = roots;
            Db.Set("hyperhq_media_roots", System.Text.Json.JsonSerializer.Serialize(roots));
            _log.LogInformation("HyperHQ shared {Count} media folders; refreshing artwork", roots.Count);
            _ = Indexer.StartInBackground();
        }
        catch (Exception ex) { _log.LogDebug("media folder discovery failed: {Msg}", ex.Message); }
    }

    public bool Can(Guest g, string action)
    {
        if (!g.Remote) return true;
        var p = _settings.RemoteGuestPerms;
        return action switch
        {
            "add" => p == RemoteGuestPerms.QueueVote,
            "vote" => p is RemoteGuestPerms.QueueVote or RemoteGuestPerms.Vote,
            "score" => true,
            "play" => p == RemoteGuestPerms.QueueVote,
            _ => false,
        };
    }

    public object StatePayload(Guest viewer, bool remote)
    {
        var s = _settings;
        var snap = Queue.Snapshot(viewer, includeVideo: !remote);
        var idx = Indexer.Status;
        object? host = null;
        if (viewer.IsHost && !remote)
        {
            var j = GetJoinInfo();
            host = new
            {
                join = j,
                hints = Controller.Hints,
                popup = new { supported = Popup.Supported, reason = Popup.Reason },
                launchMessage = Controller.LastLaunchMessage,
                index = idx,
                guests = new { total = Guests.Count(), remote = Guests.Count(true), connected = Hub.Count(), connectedRemote = Hub.Count(true) },
                setup = new { done = Setup.Done, completedAt = Setup.CompletedAt },
                settings = new
                {
                    autoAdvance = s.AutoAdvance, maxPerGuest = s.MaxPerGuest, requeueCooldownMin = s.RequeueCooldownMin,
                    launchAssist = s.LaunchAssist == LaunchAssist.NavigateOnly ? "navigate_only" : "off",
                    databasesDir = s.DatabasesDir, mediaRoot = s.MediaRoot, dataDir = s.DataDir, mock = s.Mock, tvBoard = s.TvBoard,
                    cabinetQrPopup = s.CabinetQrPopup, cabinetUpNextPopup = s.CabinetUpNextPopup, remoteMaxGuests = s.RemoteMaxGuests,
                },
            };
        }
        return new
        {
            mode = AppSettings.ModeToWire(Session.Mode),
            sessionId = Session.SessionId,
            nowPlaying = snap.NowPlaying,
            ready = snap.Ready,
            adapter = new { name = Controller.Adapter.Name, canNavigate = Controller.Adapter.Capabilities.CanNavigate },
            remote = new { enabled = s.RemoteAccess, up = RemoteUp },
            you = new
            {
                id = viewer.Id, name = viewer.Name, isHost = viewer.IsHost && !remote, remote,
                canAdd = Can(viewer, "add"), canVote = Can(viewer, "vote"), canScore = Can(viewer, "score"), canPlay = Can(viewer, "play"),
            },
            limits = new { maxPerGuest = s.MaxPerGuest, cooldownMin = s.RequeueCooldownMin },
            library = new { games = idx.Games, indexing = idx.Running, ready = idx.Games > 0 || Db.Long("SELECT COUNT(*) FROM games") > 0 },
            host,
        };
    }

    object? BuildPayload(string kind, Guest g, bool remote) => kind switch
    {
        "state" => StatePayload(g, remote),
        "queue" => Queue.Snapshot(g, includeVideo: !remote),
        "votes" => VotesPayload(g),
        "scores" => ScoresPayload(g, null),
        _ => null,
    };

    object VotesPayload(Guest g)
    {
        var snap = Queue.Snapshot(g, includeVideo: false);
        return new
        {
            counts = snap.Upcoming.ToDictionary(i => i.Id.ToString(), i => i.Votes),
            mine = snap.Upcoming.Where(i => i.MyVote).Select(i => i.Id),
        };
    }

    public object ScoresPayload(Guest g, string? gameId)
    {
        var playing = Queue.Snapshot(g, includeVideo: false).NowPlaying?.Game;
        gameId ??= playing?.Id;
        return new
        {
            gameId,
            game = gameId is null ? null : Catalog.Get(gameId, includeVideo: false),
            top = gameId is null ? [] : Scores.TopForGame(gameId, g),
            recent = Scores.RecentTonight(g),
        };
    }

    public async Task StopAsync()
    {
        try
        {
            if (_lan is null) return;
            Indexer?.StopBackgroundWork();
            await StopRemoteAsync(revoke: false);
            await Hub.CloseAllAsync(false, "Cabinet Night is restarting.");
            try { await _lan.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
            await _lan.DisposeAsync();
            _lan = null;
            Controller.Dispose();
            Popup.Dispose();
            await Controller.Adapter.DisposeAsync();
            Db.Dispose();
        }
        catch (Exception ex) { _log.LogWarning("stop: {Msg}", ex.Message); }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    public static bool IsHostHeaderAllowed(string? hostHeader)
    {
        if (string.IsNullOrEmpty(hostHeader)) return false;
        var host = hostHeader;
        if (host.StartsWith('[')) host = host[1..host.IndexOf(']')];
        else if (host.Count(c => c == ':') == 1) host = host[..host.IndexOf(':')];
        if (IPAddress.TryParse(host, out _)) return true;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        var machine = Environment.MachineName;
        return host.Equals(machine, StringComparison.OrdinalIgnoreCase)
               || host.Equals(machine + ".local", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && host.Split('.').Length == 2;
    }
}
