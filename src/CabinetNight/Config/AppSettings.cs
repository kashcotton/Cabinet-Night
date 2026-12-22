using System.Globalization;
using System.Text.Json;
using CabinetNight.Popup;

namespace CabinetNight.Config;

public enum QueueMode { Democracy, HostLock, RoundRobin }
public enum RemoteGuestPerms { QueueVote, Vote, Scores }
public enum LaunchAssist { Off, NavigateOnly }
public enum AdapterKind { Auto, Manual, Mock }

public sealed record AppSettings
{
    public string DatabasesDir { get; init; } = "";
    public string MediaRoot { get; init; } = "";
    public string DataDir { get; init; } = DefaultDataDir();

    public string RoomPin { get; init; } = "";
    public string HostPin { get; init; } = "";

    public QueueMode DefaultMode { get; init; } = QueueMode.Democracy;
    public int MaxPerGuest { get; init; } = 2;
    public int RequeueCooldownMin { get; init; } = 30;
    public bool AutoAdvance { get; init; } = true;

    public bool RemoteAccess { get; init; }
    public RemoteGuestPerms RemoteGuestPerms { get; init; } = RemoteGuestPerms.QueueVote;
    public int RemoteAutoOffHours { get; init; } = 6;
    public int RemoteMaxGuests { get; init; } = 16;
    public string RemotePin { get; init; } = "";
    public string CloudflaredPath { get; init; } = "";

    public LaunchAssist LaunchAssist { get; init; } = LaunchAssist.Off;
    public AdapterKind Adapter { get; init; } = AdapterKind.Auto;

    public int LanPort { get; init; } = 8787;
    public int RemotePort { get; init; }
    public string LanBind { get; init; } = "0.0.0.0";

    public bool VideoPreviews { get; init; } = true;
    public string FfmpegPath { get; init; } = "";
    public bool IndexOnStart { get; init; } = true;

    public bool CabinetQrPopup { get; init; } = true;
    public bool CabinetQrOnStart { get; init; } = true;
    public bool CabinetUpNextPopup { get; init; } = true;
    public bool TvBoard { get; init; }
    public int CabinetQrSeconds { get; init; } = 30;
    public PopupCorner CabinetQrCorner { get; init; } = PopupCorner.BottomRight;

    public bool Mock { get; init; }
    public int MockSessionSeconds { get; init; } = 45;

    public int EffectiveRemotePort => RemotePort > 0 ? RemotePort : LanPort + 1;

    public static string DefaultDataDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create), "CabinetNight");

    public static AppSettings From(IReadOnlyDictionary<string, string?> values, AppSettings? baseline = null)
    {
        var s = baseline ?? new AppSettings();
        var v = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);

        string Str(string k, string cur) => v.TryGetValue(k, out var x) && x is not null ? x.Trim() : cur;
        int Int(string k, int cur, int min, int max) =>
            v.TryGetValue(k, out var x) && int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? Math.Clamp(n, min, max) : cur;
        bool Bool(string k, bool cur) => v.TryGetValue(k, out var x) && x is not null ? ParseBool(x, cur) : cur;
        T En<T>(string k, T cur) where T : struct, Enum =>
            v.TryGetValue(k, out var x) && x is not null && Enum.TryParse<T>(x.Replace("_", "").Replace("-", ""), true, out var e) ? e : cur;

        s = s with
        {
            DatabasesDir = Str("databasesDir", s.DatabasesDir),
            MediaRoot = Str("mediaRoot", s.MediaRoot),
            DataDir = Str("dataDir", s.DataDir) is { Length: > 0 } dd ? dd : s.DataDir,
            RoomPin = Str("roomPin", s.RoomPin),
            HostPin = Str("hostPin", s.HostPin),
            DefaultMode = En("defaultMode", s.DefaultMode),
            MaxPerGuest = Int("maxPerGuest", s.MaxPerGuest, 1, 20),
            RequeueCooldownMin = Int("requeueCooldownMin", s.RequeueCooldownMin, 0, 24 * 60),
            AutoAdvance = Bool("autoAdvance", s.AutoAdvance),
            RemoteAccess = Bool("remoteAccess", s.RemoteAccess),
            RemoteGuestPerms = En("remoteGuestPerms", s.RemoteGuestPerms),
            RemoteAutoOffHours = Int("remoteAutoOffHours", s.RemoteAutoOffHours, 0, 48),
            RemoteMaxGuests = Int("remoteMaxGuests", s.RemoteMaxGuests, 1, 64),
            RemotePin = Str("remotePin", s.RemotePin),
            CloudflaredPath = Str("cloudflaredPath", s.CloudflaredPath),
            LaunchAssist = En("launchAssist", s.LaunchAssist),
            Adapter = En("adapter", s.Adapter),
            LanPort = Int("lanPort", s.LanPort, 1024, 65534),
            RemotePort = Int("remotePort", s.RemotePort, 0, 65535),
            LanBind = Str("lanBind", s.LanBind) is { Length: > 0 } lb ? lb : s.LanBind,
            VideoPreviews = Bool("videoPreviews", s.VideoPreviews),
            FfmpegPath = Str("ffmpegPath", s.FfmpegPath),
            IndexOnStart = Bool("indexOnStart", s.IndexOnStart),
            CabinetQrPopup = Bool("cabinetQrPopup", s.CabinetQrPopup),
            CabinetQrOnStart = Bool("cabinetQrOnStart", s.CabinetQrOnStart),
            CabinetUpNextPopup = Bool("cabinetUpNextPopup", s.CabinetUpNextPopup),
            TvBoard = Bool("tvBoard", s.TvBoard),
            CabinetQrSeconds = Int("cabinetQrSeconds", s.CabinetQrSeconds, 5, 600),
            CabinetQrCorner = En("cabinetQrCorner", s.CabinetQrCorner),
            Mock = Bool("mock", s.Mock),
            MockSessionSeconds = Int("mockSessionSeconds", s.MockSessionSeconds, 5, 3600),
        };
        return s;
    }

    static bool ParseBool(string x, bool fallback) => x.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => fallback,
    };

    public static Dictionary<string, string?> FromEnvironment(System.Collections.IDictionary env)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in env)
        {
            var k = e.Key?.ToString();
            if (k is null || !k.StartsWith("CN_", StringComparison.Ordinal)) continue;
            d[SnakeToCamel(k[3..])] = e.Value?.ToString();
        }
        return d;
    }

    public static Dictionary<string, string?> FromArgs(string[] args)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--")) continue;
            var body = a[2..];
            string? val;
            var eq = body.IndexOf('=');
            if (eq >= 0) { val = body[(eq + 1)..]; body = body[..eq]; }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) val = args[++i];
            else val = "true";
            d[SnakeToCamel(body.Replace('-', '_'))] = val;
        }
        return d;
    }

    public static Dictionary<string, string?> FromJson(JsonElement settings)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (settings.ValueKind != JsonValueKind.Object) return d;
        foreach (var p in settings.EnumerateObject())
        {
            d[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => p.Value.GetRawText(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => p.Value.GetRawText(),
            };
        }
        return d;
    }

    internal static string SnakeToCamel(string s)
    {
        var parts = s.ToLowerInvariant().Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return s;
        return parts[0] + string.Concat(parts.Skip(1).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    public static string ModeToWire(QueueMode m) => m switch
    {
        QueueMode.HostLock => "host_lock",
        QueueMode.RoundRobin => "round_robin",
        _ => "democracy",
    };

    public static bool TryModeFromWire(string? s, out QueueMode m)
    {
        m = QueueMode.Democracy;
        return s is not null && Enum.TryParse(s.Replace("_", ""), true, out m) && Enum.IsDefined(m);
    }

    public static string PermsToWire(RemoteGuestPerms p) => p switch
    {
        RemoteGuestPerms.Vote => "vote",
        RemoteGuestPerms.Scores => "scores",
        _ => "queue_vote",
    };
}
