using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CabinetNight.Remote;

public interface ITunnelProvider : IAsyncDisposable
{
    string Name { get; }
    bool IsRunning { get; }
    string? PublicUrl { get; }
    event Action? Changed;
    Task<string> StartAsync(int localPort, CancellationToken ct);
    Task StopAsync();
}

public sealed partial class CloudflaredTunnel(string configuredPath, ILogger log) : ITunnelProvider
{
    Process? _proc;
    public string Name => "cloudflare-quick-tunnel";
    public bool IsRunning => _proc is { HasExited: false } && PublicUrl is not null;
    public string? PublicUrl { get; private set; }
    public event Action? Changed;

    [GeneratedRegex(@"https://[a-z0-9-]+\.trycloudflare\.com")]
    private static partial Regex UrlRx();

    public static string? Locate(string configured)
    {
        var exe = OperatingSystem.IsWindows() ? "cloudflared.exe" : "cloudflared";
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "tools", exe) };
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Insert(0, configured);
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d.Trim('"'), exe)));
        if (!OperatingSystem.IsWindows()) candidates.AddRange(["/opt/homebrew/bin/cloudflared", "/usr/local/bin/cloudflared"]);
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<string> StartAsync(int localPort, CancellationToken ct)
    {
        await StopAsync();
        var bin = Locate(configuredPath) ?? throw new FileNotFoundException(
            "cloudflared was not found. It ships in the plugin's tools folder; for dev runs install it or set cloudflaredPath.");

        var psi = new ProcessStartInfo(bin)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "tunnel", "--no-autoupdate", "--url", $"http://127.0.0.1:{localPort}" }) psi.ArgumentList.Add(a);

        var urlTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void OnLine(string? line)
        {
            if (line is null) return;
            log.LogDebug("cloudflared: {Line}", line);
            var m = UrlRx().Match(line);
            if (m.Success) urlTcs.TrySetResult(m.Value);
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.Exited += (_, _) =>
        {
            urlTcs.TrySetException(new InvalidOperationException($"cloudflared exited (code {SafeExit(p)})."));
            if (ReferenceEquals(_proc, p))
            {
                log.LogWarning("cloudflared exited; remote link is down");
                PublicUrl = null;
                Changed?.Invoke();
            }
        };
        if (!p.Start()) throw new InvalidOperationException("Could not start cloudflared.");
        _proc = p;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            PublicUrl = await urlTcs.Task.WaitAsync(timeout.Token);
        }
        catch
        {
            await StopAsync();
            throw;
        }
        log.LogInformation("Remote link up: {Url}", PublicUrl);
        Changed?.Invoke();
        return PublicUrl;
    }

    static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    public async Task StopAsync()
    {
        var p = _proc;
        _proc = null;
        PublicUrl = null;
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) { log.LogDebug("stopping cloudflared: {Msg}", ex.Message); }
        finally { p.Dispose(); }
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
