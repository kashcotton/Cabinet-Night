namespace CabinetNight.Indexer;

public enum MediaKind { Wheel, Art, Video }

public sealed class MediaScan
{
    static readonly string[] WheelDirs =
    [
        "Images/Wheel", "Images/Wheels", "Wheel", "Wheels", "Images/Logos", "Logos", "Logo", "Clear Logos", "Clear Logo",
        "Logos (Clear)", "Wheel Art",
    ];
    static readonly string[] ArtDirs =
    [
        "Images/Box", "Images/Boxart", "Images/Box Art", "Box", "Boxart", "Box Art", "Box - Front", "Box - Front (Reconstructed)",
        "Images/Artwork1", "Artwork", "Artwork1", "Images/Flyers", "Images/Flyer", "Flyers", "Flyer", "Advert", "Advertisement Flyers",
        "Images/Snap", "Images/Snaps", "Snaps", "Snap", "Screenshots", "Screenshot", "Screenshot - Gameplay",
        "Images/Title", "Title", "Titles", "Screenshot - Game Title",
        "Images/Artwork2", "Images/Artwork3", "Images/Artwork4", "Artwork2", "Artwork3", "Artwork4",
    ];
    static readonly string[] VideoDirs =
    [
        "Video", "Videos", "Video Snaps", "Video_Snaps", "Video Snaps HQ", "Video Snaps (HQ)", "Videos/Snaps", "Video/Snaps",
        "Video/Video Snaps",
    ];

    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" };
    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".flv", ".m4v", ".mkv", ".avi", ".webm", ".mov" };

    readonly List<Dictionary<string, string>> _wheel = new(), _art = new(), _video = new();

    public MediaScan(IEnumerable<string> systemRoots)
    {
        foreach (var root in systemRoots.Where(Directory.Exists))
        {
            Collect(root, WheelDirs, ImageExt, _wheel);
            Collect(root, ArtDirs, ImageExt, _art);
            Collect(root, VideoDirs, VideoExt, _video);
        }
    }

    public static IEnumerable<string> RootsFor(string system, string mediaRoot, string databasesDir, IEnumerable<string>? extraRoots = null)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(mediaRoot) && HyperSpinXml.DirIn(mediaRoot, system) is { } a) roots.Add(a);
        var hsRoot = string.IsNullOrWhiteSpace(databasesDir) ? null : Directory.GetParent(Path.GetFullPath(databasesDir))?.FullName;
        if (hsRoot is not null && HyperSpinXml.ResolveRel(hsRoot, "Media") is { } m && HyperSpinXml.DirIn(m, system) is { } b) roots.Add(b);
        foreach (var extra in extraRoots ?? [])
        {
            try
            {
                if (!Directory.Exists(extra)) continue;
                if (Path.GetFileName(Path.TrimEndingDirectorySeparator(extra)).Equals(system, StringComparison.OrdinalIgnoreCase)) roots.Add(extra);
                if (HyperSpinXml.DirIn(extra, system) is { } c) roots.Add(c);
                if (HyperSpinXml.ResolveRel(extra, "Media") is { } em && HyperSpinXml.DirIn(em, system) is { } d) roots.Add(d);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> RootsFrom(CabinetNight.Plugin.DataResult res)
    {
        var data = res.Data.ValueKind != System.Text.Json.JsonValueKind.Undefined ? res.Data : res.Raw;
        return data.ValueKind == System.Text.Json.JsonValueKind.Undefined ? [] : DirectoriesIn(data);
    }

    public static IReadOnlyList<string> DirectoriesIn(System.Text.Json.JsonElement json, int max = 64)
    {
        var found = new List<string>();
        void Walk(System.Text.Json.JsonElement e, int depth)
        {
            if (found.Count >= max || depth > 8) return;
            switch (e.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject()) Walk(p.Value, depth + 1);
                    break;
                case System.Text.Json.JsonValueKind.Array:
                    foreach (var v in e.EnumerateArray()) Walk(v, depth + 1);
                    break;
                case System.Text.Json.JsonValueKind.String:
                    var s = e.GetString();
                    if (string.IsNullOrWhiteSpace(s) || s.Length > 1024 || !Path.IsPathFullyQualified(s)) return;
                    try
                    {
                        var full = Path.GetFullPath(s);
                        if (Directory.Exists(full) && !found.Contains(full, StringComparer.OrdinalIgnoreCase)) found.Add(full);
                    }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
                    break;
            }
        }
        Walk(json, 0);
        return found;
    }

    static void Collect(string root, string[] rels, HashSet<string> exts, List<Dictionary<string, string>> into)
    {
        foreach (var rel in rels)
        {
            var dir = HyperSpinXml.ResolveRel(root, rel);
            if (dir is null) continue;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    if (!exts.Contains(Path.GetExtension(f))) continue;
                    map.TryAdd(Path.GetFileNameWithoutExtension(f), f);
                }
            }
            catch (UnauthorizedAccessException) { continue; }
            if (map.Count > 0) into.Add(map);
        }
    }

    public string? Find(MediaKind kind, string romName, string title)
    {
        var maps = kind switch { MediaKind.Wheel => _wheel, MediaKind.Art => _art, _ => _video };
        foreach (var key in Keys(romName, title))
            foreach (var m in maps)
                if (m.TryGetValue(key, out var path)) return path;
        return null;
    }

    static IEnumerable<string> Keys(string rom, string title)
    {
        yield return rom;
        yield return title;
        var safe = title.Replace(":", " -").Replace("/", "_").Replace("?", "").Replace("*", "").Replace("\"", "'");
        if (safe != title) yield return safe;
        var underscore = title.Replace(":", "_").Replace("/", "_");
        if (underscore != title) yield return underscore;
    }
}
