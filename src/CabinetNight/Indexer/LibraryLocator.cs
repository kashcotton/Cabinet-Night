namespace CabinetNight.Indexer;

public static class LibraryLocator
{
    public static string? FindDatabases(string? pluginDir = null, IEnumerable<string>? extraRoots = null) =>
        FindAll(pluginDir, extraRoots).FirstOrDefault()?.DatabasesDir;

    public static IEnumerable<LibraryInfo> FindAll(string? pluginDir = null, IEnumerable<string>? extraRoots = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in Candidates(pluginDir ?? AppContext.BaseDirectory, extraRoots))
            if (Inspect(root) is { } info && seen.Add(info.DatabasesDir)) yield return info;
    }

    public static LibraryInfo? Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(full)) return null;
            string? db = null;
            if (HyperSpinXml.DirIn(full, "Databases") is { } inner && HyperSpinXml.ReadSystems(inner).Count > 0) db = inner;
            else if (Path.GetFileName(full).Equals("Databases", StringComparison.OrdinalIgnoreCase) && HyperSpinXml.ReadSystems(full).Count > 0) db = full;
            if (db is null) return null;
            var root = Directory.GetParent(db)!.FullName;
            var systems = HyperSpinXml.ReadSystems(db);
            var media = HyperSpinXml.ResolveRel(root, "Media");
            return new LibraryInfo(root, db, media, systems.Count, systems.Take(6).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    public static BrowseResult Browse(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new BrowseResult(null, null, Roots(), null);
        try
        {
            if (!Path.IsPathFullyQualified(path)) return new BrowseResult(null, null, Roots(), null);
            var full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) return new BrowseResult(null, null, Roots(), null);
            var dirs = new List<BrowseDir>();
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false };
            foreach (var d in Directory.EnumerateDirectories(full, "*", opts).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.') || name.StartsWith('$')) continue;
                dirs.Add(new BrowseDir(name, d));
                if (dirs.Count >= 400) break;
            }
            var parent = Directory.GetParent(full)?.FullName;
            return new BrowseResult(full, parent, dirs, Inspect(full));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return new BrowseResult(null, null, Roots(), null);
        }
    }

    static List<BrowseDir> Roots()
    {
        var list = new List<BrowseDir>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                bool ready;
                try { ready = d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network; } catch { ready = false; }
                if (ready) list.Add(new BrowseDir(d.Name.TrimEnd('\\'), d.RootDirectory.FullName));
            }
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (Directory.Exists(home)) list.Add(new BrowseDir("Home", home));
            foreach (var m in new[] { "/media", "/mnt", "/run/media", "/opt", "/" })
                if (Directory.Exists(m)) list.Add(new BrowseDir(m, m));
        }
        return list;
    }

    static IEnumerable<string> Candidates(string pluginDir, IEnumerable<string>? extraRoots)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dir = new DirectoryInfo(Path.GetFullPath(pluginDir));
        for (var i = 0; i < 5 && dir is not null; i++, dir = dir.Parent)
            if (seen.Add(dir.FullName)) yield return dir.FullName;

        foreach (var r in extraRoots ?? []) if (seen.Add(r)) yield return r;

        if (OperatingSystem.IsWindows())
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (seen.Add(Path.Combine(programData, "HyperSpin"))) yield return Path.Combine(programData, "HyperSpin");
            foreach (var drive in DriveInfo.GetDrives())
            {
                bool ready;
                try { ready = drive.IsReady && drive.DriveType is DriveType.Fixed or DriveType.Removable; } catch { ready = false; }
                if (!ready) continue;
                foreach (var rel in new[] { "HyperSpin", @"Arcade\HyperSpin", @"Games\HyperSpin", @"Emulation\HyperSpin" })
                {
                    var p = Path.Combine(drive.RootDirectory.FullName, rel);
                    if (seen.Add(p)) yield return p;
                }
            }
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var p in new[] { Path.Combine(home, "HyperSpin"), Path.Combine(home, "Games", "HyperSpin"), Path.Combine(home, "Arcade", "HyperSpin"), "/opt/HyperSpin" })
                if (seen.Add(p)) yield return p;
        }
    }
}

public sealed record LibraryInfo(string Root, string DatabasesDir, string? MediaDir, int Systems, IReadOnlyList<string> SampleSystems);

public sealed record BrowseDir(string Name, string Path);

public sealed record BrowseResult(string? Path, string? Parent, IReadOnlyList<BrowseDir> Dirs, LibraryInfo? Library);
