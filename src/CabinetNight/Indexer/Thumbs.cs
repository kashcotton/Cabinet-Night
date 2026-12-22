using System.Diagnostics;
using SkiaSharp;

namespace CabinetNight.Indexer;

public sealed class Thumbs(string cacheDir, ILogger log)
{
    public string CacheDir { get; } = cacheDir;

    public static (int W, int H) MaxSize(MediaKind kind) => kind switch
    {
        MediaKind.Wheel => (480, 220),
        _ => (360, 480),
    };

    public string RelPath(string gameId, MediaKind kind) =>
        $"{gameId[..2]}/{gameId}-{kind.ToString().ToLowerInvariant()}.{(kind == MediaKind.Video ? "mp4" : "webp")}";

    public string FullPath(string rel) => Path.Combine(CacheDir, rel.Replace('/', Path.DirectorySeparatorChar));

    public bool IsFresh(string rel, string src)
    {
        var outFile = new FileInfo(FullPath(rel));
        return outFile.Exists && outFile.Length > 0 && outFile.LastWriteTimeUtc >= File.GetLastWriteTimeUtc(src);
    }

    public bool MakeImage(string src, string gameId, MediaKind kind, out string rel)
    {
        rel = RelPath(gameId, kind);
        if (IsFresh(rel, src)) return true;
        try
        {
            using var input = File.OpenRead(src);
            using var bmp = SKBitmap.Decode(input);
            if (bmp is null || bmp.Width == 0) return false;

            var (mw, mh) = MaxSize(kind);
            var scale = Math.Min(1.0, Math.Min((double)mw / bmp.Width, (double)mh / bmp.Height));
            var w = Math.Max(1, (int)Math.Round(bmp.Width * scale));
            var h = Math.Max(1, (int)Math.Round(bmp.Height * scale));

            using var resized = scale < 1.0
                ? bmp.Resize(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell))
                : bmp.Copy();
            if (resized is null) return false;
            using var img = SKImage.FromBitmap(resized);
            using var data = img.Encode(SKEncodedImageFormat.Webp, 80);
            if (data is null) return false;

            WriteAtomic(FullPath(rel), s => data.SaveTo(s));
            return true;
        }
        catch (Exception ex)
        {
            log.LogDebug("thumb failed for {Src}: {Msg}", src, ex.Message);
            return false;
        }
    }

    static void WriteAtomic(string dest, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".tmp";
        using (var fs = File.Create(tmp)) write(fs);
        File.Move(tmp, dest, overwrite: true);
    }

    public static string? FindFfmpeg(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(OperatingSystem.IsWindows() ? [] : new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin" });
        foreach (var d in dirs)
        {
            var p = Path.Combine(d.Trim('"'), exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public async Task<string?> MakePreviewAsync(string ffmpeg, string src, string gameId, CancellationToken ct)
    {
        var rel = RelPath(gameId, MediaKind.Video);
        var dest = FullPath(rel);
        if (IsFresh(rel, src)) return rel;
        if (File.Exists(dest + ".failed") && File.GetLastWriteTimeUtc(dest + ".failed") >= File.GetLastWriteTimeUtc(src)) return null;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".tmp.mp4";

        foreach (var offset in new[] { "3", "0" })
        {
            var psi = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", offset, "-t", "8", "-i", src,
                         "-an", "-vf", "scale=-2:240,fps=24", "-c:v", "libx264", "-preset", "veryfast", "-crf", "30",
                         "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-y", tmp,
                     })
                psi.ArgumentList.Add(a);

            using var p = Process.Start(psi);
            if (p is null) return null;
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            var errTask = p.StandardError.ReadToEndAsync(ct);
            _ = p.StandardOutput.ReadToEndAsync(ct);
            try
            {
                await p.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                throw;
            }
            if (p.ExitCode == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 1024)
            {
                File.Move(tmp, dest, overwrite: true);
                return rel;
            }
            log.LogDebug("ffmpeg failed ({Code}) for {Src}: {Err}", p.ExitCode, src, (await errTask).Trim());
        }
        try { File.Delete(tmp); } catch { }
        File.WriteAllText(dest + ".failed", "");
        return null;
    }
}
