using System.Text.Json;
using System.Text.Json.Serialization;

namespace CabinetNight.Config;

public sealed class SetupStore
{
    public static readonly string[] Keys = ["databasesDir", "mediaRoot", "tvBoard", "cabinetQrPopup", "cabinetUpNextPopup", "remoteGuestPerms", "remoteMaxGuests"];

    sealed class Entry
    {
        public string? Value { get; set; }
        public string? Plugin { get; set; }
    }

    sealed class Doc
    {
        public bool Done { get; set; }
        public long? CompletedAt { get; set; }
        public Dictionary<string, Entry> Prefs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly string _path;
    readonly object _gate = new();
    Doc _doc;

    SetupStore(string path, Doc doc) { _path = path; _doc = doc; }

    public static SetupStore Load(string dataDir)
    {
        var path = Path.Combine(dataDir, "setup.json");
        Doc doc;
        try { doc = File.Exists(path) ? JsonSerializer.Deserialize<Doc>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { doc = new(); }
        doc.Prefs = new Dictionary<string, Entry>(doc.Prefs.Where(p => Keys.Contains(p.Key, StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        return new SetupStore(path, doc);
    }

    public bool Done { get { lock (_gate) return _doc.Done; } }
    public long? CompletedAt { get { lock (_gate) return _doc.CompletedAt; } }

    public AppSettings Apply(AppSettings plugin)
    {
        Dictionary<string, string?> vals;
        lock (_gate)
            vals = _doc.Prefs
                .Where(p => p.Value.Plugin == Current(plugin, p.Key))
                .ToDictionary(p => p.Key, p => p.Value.Value, StringComparer.OrdinalIgnoreCase);
        return vals.Count == 0 ? plugin : AppSettings.From(vals, plugin);
    }

    public void Save(AppSettings plugin, IReadOnlyDictionary<string, string?> prefs, bool? done = null)
    {
        lock (_gate)
        {
            foreach (var (k, v) in prefs)
            {
                if (!Keys.Contains(k, StringComparer.OrdinalIgnoreCase)) continue;
                _doc.Prefs[k] = new Entry { Value = v ?? "", Plugin = Current(plugin, k) };
            }
            if (done is true) { _doc.Done = true; _doc.CompletedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }
            if (done is false) _doc.Done = false;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_doc, Json));
            File.Move(tmp, _path, overwrite: true);
        }
    }

    public static string Current(AppSettings s, string key) => key.ToLowerInvariant() switch
    {
        "databasesdir" => s.DatabasesDir,
        "mediaroot" => s.MediaRoot,
        "tvboard" => B(s.TvBoard),
        "cabinetqrpopup" => B(s.CabinetQrPopup),
        "cabinetupnextpopup" => B(s.CabinetUpNextPopup),
        "remoteguestperms" => AppSettings.PermsToWire(s.RemoteGuestPerms),
        "remotemaxguests" => s.RemoteMaxGuests.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => "",
    };

    static string B(bool b) => b ? "true" : "false";
}
