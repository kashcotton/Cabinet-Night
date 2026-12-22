using CabinetNight.Data;

namespace CabinetNight.Adapter;

public sealed class MockAdapter(ILogger log, int sessionSeconds, int startDelaySeconds = 4) : ManualHandoffAdapter(log)
{
    CancellationTokenSource? _cts;
    string? _pendingId;

    public override string Name => "mock";
    public override AdapterCapabilities Capabilities => new(false, true, true);

    public override Task<LaunchRequestResult> RequestLaunchAsync(GameRef game, CancellationToken ct = default)
    {
        if (_pendingId == game.Id) return Task.FromResult(new LaunchRequestResult(true, "mock", $"{game.Title} is already starting."));
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _pendingId = game.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(startDelaySeconds), cts.Token);
                Log.LogInformation("[mock] {Title} started", game.Title);
                await RaiseStartAsync(new NowPlayingInfo(game, Db.Now(), "mock"));
                await Task.Delay(TimeSpan.FromSeconds(sessionSeconds), cts.Token);
                Log.LogInformation("[mock] {Title} ended", game.Title);
                _pendingId = null;
                await RaiseEndAsync("mock-timer");
            }
            catch (OperationCanceledException) { }
        });
        return Task.FromResult(new LaunchRequestResult(true, "mock",
            $"[mock] {game.Title} will start in {startDelaySeconds}s and end after {sessionSeconds}s."));
    }

    public override Task HostConfirmedStartAsync(GameRef game)
    {
        CancelTimers();
        return base.HostConfirmedStartAsync(game);
    }

    public override Task HostConfirmedEndAsync(string reason)
    {
        CancelTimers();
        return base.HostConfirmedEndAsync(reason);
    }

    public void CancelTimers() { _cts?.Cancel(); _pendingId = null; }

    public override ValueTask DisposeAsync() { CancelTimers(); return ValueTask.CompletedTask; }
}
