using CabinetNight.Data;
using CabinetNight.Domain;

namespace CabinetNight.Adapter;

public class ManualHandoffAdapter : IHyperSpinAdapter
{
    readonly List<Func<SessionEndInfo, Task>> _end = new();
    readonly List<Func<NowPlayingInfo, Task>> _start = new();
    protected readonly ILogger Log;
    NowPlayingInfo? _now;

    public ManualHandoffAdapter(ILogger log) => Log = log;

    public virtual string Name => "manual";
    public virtual AdapterCapabilities Capabilities => new(false, false, false);
    public event Action<AdapterHint>? Hint;

    public Task<NowPlayingInfo?> GetNowPlayingAsync(CancellationToken ct = default) => Task.FromResult(_now);

    public virtual Task<LaunchRequestResult> RequestLaunchAsync(GameRef game, CancellationToken ct = default) =>
        Task.FromResult(new LaunchRequestResult(true, "manual", $"Host: start {game.Title} ({game.System}) on the cabinet, then tap It's playing."));

    public IDisposable OnSessionEnd(Func<SessionEndInfo, Task> handler) => Subscribe(_end, handler);
    public IDisposable OnSessionStart(Func<NowPlayingInfo, Task> handler) => Subscribe(_start, handler);

    public virtual Task HostConfirmedStartAsync(GameRef game) => RaiseStartAsync(new NowPlayingInfo(game, Db.Now(), "host"));
    public virtual Task HostConfirmedEndAsync(string reason) => RaiseEndAsync(reason);

    public virtual Task<OpResult> NavigateToAsync(GameRef game, CancellationToken ct = default) =>
        Task.FromResult(OpResult.Fail("invalid", "Send to wheel is not available with this adapter."));

    protected async Task RaiseStartAsync(NowPlayingInfo info)
    {
        _now = info;
        foreach (var h in Snapshot(_start)) await Safe(() => h(info));
    }

    protected async Task RaiseEndAsync(string reason)
    {
        var info = new SessionEndInfo(_now?.Game, reason);
        _now = null;
        foreach (var h in Snapshot(_end)) await Safe(() => h(info));
    }

    protected void RaiseHint(string kind, string message) =>
        Hint?.Invoke(new AdapterHint(Guid.NewGuid().ToString("N")[..8], kind, message, Db.Now()));

    async Task Safe(Func<Task> f)
    {
        try { await f(); }
        catch (Exception ex) { Log.LogError(ex, "adapter handler failed"); }
    }

    static List<T> Snapshot<T>(List<T> l) { lock (l) return l.ToList(); }

    static IDisposable Subscribe<T>(List<T> l, T h)
    {
        lock (l) l.Add(h);
        return new Unsub(() => { lock (l) l.Remove(h); });
    }

    sealed class Unsub(Action a) : IDisposable { public void Dispose() => a(); }

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
