using System.Diagnostics;

namespace CabinetNight.Indexer;

public sealed record ArtworkCoverage(int Systems, int Games, int Wheel, int Art, int Video, bool Partial, IReadOnlyList<string> MediaFolders);

public static class ArtworkCheck
{
    public static ArtworkCoverage Run(string databasesDir, string mediaRoot, IReadOnlyList<string> extraRoots, TimeSpan budget, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var systems = HyperSpinXml.ReadSystems(databasesDir);
        int games = 0, wheel = 0, art = 0, video = 0, done = 0;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sys in systems)
        {
            if (sw.Elapsed > budget || ct.IsCancellationRequested) break;
            var xml = HyperSpinXml.SystemXmlPath(databasesDir, sys);
            if (xml is null) continue;
            IReadOnlyList<XmlGame> list;
            try { list = HyperSpinXml.ReadGames(xml); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            var roots = MediaScan.RootsFor(sys, mediaRoot, databasesDir, extraRoots).ToList();
            foreach (var r in roots) folders.Add(r);
            var media = new MediaScan(roots);
            foreach (var g in list)
            {
                games++;
                if (media.Find(MediaKind.Wheel, g.Name, g.Title) is not null) wheel++;
                if (media.Find(MediaKind.Art, g.Name, g.Title) is not null) art++;
                if (media.Find(MediaKind.Video, g.Name, g.Title) is not null) video++;
            }
            done++;
        }
        var parents = folders.Select(f => Directory.GetParent(f)?.FullName ?? f).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        return new ArtworkCoverage(done, games, wheel, art, video, done < systems.Count, parents);
    }
}
