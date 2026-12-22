namespace CabinetNight.Indexer;

public enum MediaKind { Wheel, Art, Video }

public sealed class MediaScan
{
    static readonly string[] WheelDirs = ["Images/Wheel", "Wheel", "Wheels", "Logos", "Logo", "Clear Logos"];
    static readonly string[] ArtDirs =
    [
        "Box", "Boxart", "Box Art", "Box - Front", "Images/Artwork1", "Artwork", "Artwork1", "Flyers", "Flyer",
        "Snaps", "Snap", "Screenshots", "Screenshot", "Title", "Images/Artwork2", "Images/Artwork3", "Images/Artwork4",
    ];
    static readonly string[] VideoDirs = ["Video", "Videos", "Video Snaps", "Video_Snaps", "Video Snaps HQ", "Video Snaps (HQ)"];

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

    public static IEnumerable<string> RootsFor(string system, string mediaRoot, string databasesDir)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(mediaRoot) && HyperSpinXml.DirIn(mediaRoot, system) is { } a) roots.Add(a);
        var hsRoot = string.IsNullOrWhiteSpace(databasesDir) ? null : Directory.GetParent(Path.GetFullPath(databasesDir))?.FullName;
        if (hsRoot is not null && HyperSpinXml.ResolveRel(hsRoot, "Media") is { } m && HyperSpinXml.DirIn(m, system) is { } b) roots.Add(b);
        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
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
