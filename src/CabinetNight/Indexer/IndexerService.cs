using System.Security.Cryptography;
using System.Text;
using CabinetNight.Config;
using CabinetNight.Data;

namespace CabinetNight.Indexer;

public sealed record IndexStatus(
    bool Running, string Phase, int SystemsDone, int SystemsTotal, int Games, int VideosPending,
    long? LastRunAt, string? Error, bool FfmpegFound);

public sealed class IndexerService(Db db, Func<AppSettings> settings, ILogger log)
{
    readonly SemaphoreSlim _runLock = new(1, 1);
    CancellationTokenSource? _videoCts;
    volatile IndexStatus _status = new(false, "idle", 0, 0, 0, 0, null, null, false);

    public IndexStatus Status => _status;
    public event Action? Changed;

    public string CacheDir => Path.Combine(settings().DataDir, "cache");

    public IReadOnlyList<string> ExtraMediaRoots { get; set; } = [];

    public static string GameId(string system, string rom)
    {
        var h = SHA1.HashData(Encoding.UTF8.GetBytes(system.ToLowerInvariant() + "\n" + rom.ToLowerInvariant()));
        return Convert.ToHexStringLower(h)[..16];
    }

    void Set(IndexStatus s) { _status = s; Changed?.Invoke(); }

    public Task StartInBackground() => Task.Run(async () =>
    {
        try { await RunAsync(CancellationToken.None); }
        catch (Exception ex) { log.LogError(ex, "index failed"); }
    });

    public async Task RunAsync(CancellationToken ct)
    {
        if (!await _runLock.WaitAsync(0, ct)) return;
        try
        {
            var s = settings();
            var ffmpeg = s.VideoPreviews ? Thumbs.FindFfmpeg(s.FfmpegPath) : null;
            var thumbs = new Thumbs(CacheDir, log);
            Directory.CreateDirectory(CacheDir);

            if (string.IsNullOrWhiteSpace(s.DatabasesDir))
            {
                var found = LibraryLocator.FindDatabases();
                if (found is null)
                {
                    Set(_status with { Running = false, Phase = "not configured", Error = "Cabinet Night doesn't know where HyperSpin is yet. Open the host console and run setup.", FfmpegFound = ffmpeg is not null });
                    return;
                }
                log.LogInformation("Found the HyperSpin library at {Dir}", found);
                s = s with { DatabasesDir = found };
            }
            else if (!Directory.Exists(s.DatabasesDir))
            {
                Set(_status with { Running = false, Phase = "not configured", Error = "The HyperSpin folder Cabinet Night was set up with isn't there any more. Run setup again from the host console.", FfmpegFound = ffmpeg is not null });
                return;
            }

            var runStart = Db.Now();
            var systems = HyperSpinXml.ReadSystems(s.DatabasesDir);
            Set(new IndexStatus(true, "scanning", 0, systems.Count, 0, 0, _status.LastRunAt, null, ffmpeg is not null));
            log.LogInformation("Indexing {Count} systems from {Dir}", systems.Count, s.DatabasesDir);

            var total = 0;
            var scanned = new List<string>();
            for (var i = 0; i < systems.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var sys = systems[i];
                try
                {
                    total += await IndexSystemAsync(sys, s, thumbs, runStart, ct);
                    scanned.Add(sys);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Skipping system {System}: {Msg}", sys, ex.Message);
                }
                Set(_status with { SystemsDone = i + 1, Games = total });
            }

            db.Tx(() =>
            {
                foreach (var sys in scanned)
                    db.Exec("DELETE FROM games WHERE system=$s AND seen_at<$t", ("$s", sys), ("$t", runStart));
                db.Exec("DELETE FROM systems WHERE seen_at<$t", ("$t", runStart));
                db.Exec($"DELETE FROM games WHERE system NOT IN (SELECT name FROM systems)");
            });

            var pending = ffmpeg is null ? 0 : (int)db.Long("SELECT COUNT(*) FROM games WHERE video_src IS NOT NULL AND video IS NULL");
            Set(_status with { Running = false, Phase = "done", Games = total, VideosPending = pending, LastRunAt = Db.Now() });
            log.LogInformation("Index complete: {Games} games", total);

            if (ffmpeg is not null && pending > 0) StartVideoWorker(ffmpeg, thumbs);
        }
        catch (OperationCanceledException)
        {
            Set(_status with { Running = false, Phase = "cancelled" });
        }
        catch (Exception ex)
        {
            Set(_status with { Running = false, Phase = "error", Error = ex.Message });
            throw;
        }
        finally
        {
            _runLock.Release();
        }
    }

    async Task<int> IndexSystemAsync(string sys, AppSettings s, Thumbs thumbs, long runStart, CancellationToken ct)
    {
        var xml = HyperSpinXml.SystemXmlPath(s.DatabasesDir, sys) ?? throw new FileNotFoundException("system XML missing");
        var games = HyperSpinXml.ReadGames(xml);
        var media = new MediaScan(MediaScan.RootsFor(sys, s.MediaRoot, s.DatabasesDir, ExtraMediaRoots));

        var rows = new System.Collections.Concurrent.ConcurrentBag<(XmlGame G, string Id, string? Wheel, string? Art, string? WheelSrc, string? ArtSrc, string? VideoSrc)>();
        await Parallel.ForEachAsync(games, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = ct },
            (g, _) =>
            {
                var id = GameId(sys, g.Name);
                var wheelSrc = media.Find(MediaKind.Wheel, g.Name, g.Title);
                var artSrc = media.Find(MediaKind.Art, g.Name, g.Title);
                var videoSrc = media.Find(MediaKind.Video, g.Name, g.Title);
                string? wheel = null, art = null;
                if (wheelSrc is not null && thumbs.MakeImage(wheelSrc, id, MediaKind.Wheel, out var w)) wheel = w;
                if (artSrc is not null && thumbs.MakeImage(artSrc, id, MediaKind.Art, out var a)) art = a;
                rows.Add((g, id, wheel, art, wheelSrc, artSrc, videoSrc));
                return ValueTask.CompletedTask;
            });

        db.Tx(() =>
        {
            db.Exec("INSERT INTO systems(name,game_count,seen_at) VALUES($n,$c,$t) ON CONFLICT(name) DO UPDATE SET game_count=excluded.game_count, seen_at=excluded.seen_at",
                ("$n", sys), ("$c", rows.Count), ("$t", runStart));
            foreach (var r in rows)
            {
                var g = r.G;
                var search = string.Join(' ', new[] { g.Title, g.Name, sys, g.Manufacturer, g.Year, g.Genre }.Where(x => x is not null)).ToLowerInvariant();
                var existingVideo = r.VideoSrc is not null && File.Exists(thumbs.FullPath(thumbs.RelPath(r.Id, MediaKind.Video)))
                                    && thumbs.IsFresh(thumbs.RelPath(r.Id, MediaKind.Video), r.VideoSrc)
                    ? thumbs.RelPath(r.Id, MediaKind.Video) : null;
                db.Exec("""
                    INSERT INTO games(id,system,name,title,year,manufacturer,genre,rating,players,wheel,art,video,wheel_src,art_src,video_src,search,seen_at)
                    VALUES($id,$sys,$name,$title,$year,$man,$genre,$rating,$players,$wheel,$art,$video,$ws,$as,$vs,$search,$t)
                    ON CONFLICT(id) DO UPDATE SET system=excluded.system, name=excluded.name, title=excluded.title, year=excluded.year,
                      manufacturer=excluded.manufacturer, genre=excluded.genre, rating=excluded.rating, players=excluded.players,
                      wheel=excluded.wheel, art=excluded.art, video=excluded.video, wheel_src=excluded.wheel_src, art_src=excluded.art_src,
                      video_src=excluded.video_src, search=excluded.search, seen_at=excluded.seen_at
                    """,
                    ("$id", r.Id), ("$sys", sys), ("$name", g.Name), ("$title", g.Title), ("$year", g.Year), ("$man", g.Manufacturer),
                    ("$genre", g.Genre), ("$rating", g.Rating), ("$players", g.Players), ("$wheel", r.Wheel), ("$art", r.Art),
                    ("$video", existingVideo), ("$ws", r.WheelSrc), ("$as", r.ArtSrc), ("$vs", r.VideoSrc), ("$search", search), ("$t", runStart));
            }
        });
        return rows.Count;
    }

    void StartVideoWorker(string ffmpeg, Thumbs thumbs)
    {
        _videoCts?.Cancel();
        var cts = _videoCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var batch = db.Query("SELECT id, video_src FROM games WHERE video_src IS NOT NULL AND video IS NULL ORDER BY rowid LIMIT 25",
                        r => (Id: r.GetString(0), Src: r.GetString(1)));
                    if (batch.Count == 0) break;
                    var progressed = false;
                    foreach (var (id, src) in batch)
                    {
                        if (cts.IsCancellationRequested) return;
                        var rel = await thumbs.MakePreviewAsync(ffmpeg, src, id, cts.Token);
                        db.Exec("UPDATE games SET video=$v WHERE id=$id", ("$v", rel ?? ""), ("$id", id));
                        progressed = true;
                        Set(_status with { VideosPending = Math.Max(0, _status.VideosPending - 1) });
                    }
                    if (!progressed) break;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogWarning("video preview worker stopped: {Msg}", ex.Message); }
        });
    }

    public void StopBackgroundWork() => _videoCts?.Cancel();
}
