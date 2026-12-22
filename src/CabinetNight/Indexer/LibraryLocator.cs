namespace CabinetNight.Indexer;

public static class LibraryLocator
{
    public static string? FindDatabases(string? pluginDir = null, IEnumerable<string>? extraRoots = null)
    {
        foreach (var root in Candidates(pluginDir ?? AppContext.BaseDirectory, extraRoots))
        {
            try
            {
                if (HyperSpinXml.DirIn(root, "Databases") is { } db && HyperSpinXml.ReadSystems(db).Count > 0) return db;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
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
