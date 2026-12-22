using CabinetNight.Adapter;
using CabinetNight.Config;
using CabinetNight.Data;
using CabinetNight.Server;

namespace CabinetNight.Domain;

public sealed class CabinetController : IDisposable
{
    readonly QueueService _queue;
    readonly SessionService _session;
    readonly Catalog _catalog;
    readonly StateHub _hub;
    readonly Func<AppSettings> _settings;
    readonly ILogger _log;
    readonly List<IDisposable> _subs = new();
    readonly List<AdapterHint> _hints = new();
    readonly SemaphoreSlim _gate = new(1, 1);

    public IHyperSpinAdapter Adapter { get; }
    public string? LastLaunchMessage { get; private set; }

    public event Action? QueueRanDry;
    public event Action<QueueRow, GameDto>? GameCalled;

    public CabinetController(IHyperSpinAdapter adapter, QueueService queue, SessionService session, Catalog catalog,
        StateHub hub, Func<AppSettings> settings, ILogger log)
    {
        Adapter = adapter;
        _queue = queue;
        _session = session;
        _catalog = catalog;
        _hub = hub;
        _settings = settings;
        _log = log;
        _subs.Add(adapter.OnSessionStart(OnStartAsync));
        _subs.Add(adapter.OnSessionEnd(OnEndAsync));
        adapter.Hint += OnHint;
    }

    public IReadOnlyList<AdapterHint> Hints { get { lock (_hints) return _hints.ToList(); } }

    void OnHint(AdapterHint h)
    {
        lock (_hints)
        {
            _hints.Insert(0, h);
            if (_hints.Count > 5) _hints.RemoveRange(5, _hints.Count - 5);
        }
        _hub.Broadcast("state");
    }

    public void Alert(string id, string message) =>
        OnHint(new AdapterHint(id + "-" + Db.Now(), "security", message, Db.Now()));

    public void DismissHint(string id)
    {
        lock (_hints) _hints.RemoveAll(h => h.Id == id);
        _hub.Broadcast("state");
    }

    async Task OnStartAsync(NowPlayingInfo info)
    {
        await _gate.WaitAsync();
        try
        {
            if (info.Game is null) return;
            var row = _queue.ActiveRows().Where(r => r.GameId == info.Game.Id)
                .OrderBy(r => r.Status == "ready" ? 0 : 1).FirstOrDefault();
            if (row is not null) _queue.MarkPlaying(row.Id);
            LastLaunchMessage = null;
        }
        finally { _gate.Release(); }
        _hub.Broadcast("state", "queue", "votes", "scores");
    }

    async Task OnEndAsync(SessionEndInfo info)
    {
        await _gate.WaitAsync();
        try { _queue.MarkDone(); }
        finally { _gate.Release(); }
        if (_settings().AutoAdvance) await CallNextAsync();
        if (!_queue.ActiveRows().Any()) QueueRanDry?.Invoke();
        _hub.Broadcast("state", "queue", "votes", "scores");
    }

    public async Task<OpResult> CallNextAsync()
    {
        QueueRow? row;
        await _gate.WaitAsync();
        try
        {
            if (_queue.ActiveRows().Any(r => r.Status == "playing"))
                return OpResult.Fail("busy", "A game is still playing. Mark it done first.");
            row = _queue.PromoteNext();
        }
        finally { _gate.Release(); }

        _hub.Broadcast("state", "queue", "votes");
        if (row is null) return OpResult.Success(message: "The queue is empty.");
        var game = _catalog.Get(row.GameId);
        if (game is null) return OpResult.Fail("not_found", "That game is no longer in the library.");
        GameCalled?.Invoke(row, game);
        var res = await Adapter.RequestLaunchAsync(GameRef.From(game));
        LastLaunchMessage = res.Message;
        _hub.Broadcast("state");
        return OpResult.Success(new { queueId = row.Id, game.Title, res.Mode }, res.Message);
    }

    public async Task<OpResult> ConfirmPlayingAsync(long? queueId)
    {
        var rows = _queue.ActiveRows();
        var row = queueId is null ? rows.FirstOrDefault(r => r.Status == "ready") : rows.FirstOrDefault(r => r.Id == queueId);
        if (row is null) return OpResult.Fail("not_found", "Nothing is ready. Call the next game first.");
        var game = _catalog.Get(row.GameId);
        if (game is null) return OpResult.Fail("not_found", "That game is no longer in the library.");
        await Adapter.HostConfirmedStartAsync(GameRef.From(game));
        return OpResult.Success(message: $"{game.Title} is now playing.");
    }

    public async Task<OpResult> ConfirmDoneAsync()
    {
        if (!_queue.ActiveRows().Any(r => r.Status == "playing") && await Adapter.GetNowPlayingAsync() is null)
            return OpResult.Fail("not_found", "Nothing is playing.");
        await Adapter.HostConfirmedEndAsync("host");
        return OpResult.Success();
    }

    public async Task<OpResult> SkipAsync(long queueId)
    {
        var row = _queue.Find(queueId);
        if (row is null) return OpResult.Fail("not_found", "That pick isn't in the queue.");
        var res = _queue.Skip(queueId);
        if (row.Status == "playing") await Adapter.HostConfirmedEndAsync("skipped");
        _hub.Broadcast("state", "queue", "votes");
        return res;
    }

    public OpResult SetMode(QueueMode mode)
    {
        var old = _session.Mode;
        if (old == mode) return OpResult.Success();
        if (mode == QueueMode.HostLock) _queue.FreezeOrder(old);
        _session.Mode = mode;
        _hub.Broadcast("state", "queue", "votes");
        return OpResult.Success(message: $"Queue mode: {AppSettings.ModeToWire(mode).Replace('_', ' ')}.");
    }

    public async Task<OpResult> NavigateAsync(long queueId)
    {
        var row = _queue.Find(queueId);
        if (row is null) return OpResult.Fail("not_found", "That pick isn't in the queue.");
        var game = _catalog.Get(row.GameId);
        if (game is null) return OpResult.Fail("not_found", "That game is no longer in the library.");
        return await Adapter.NavigateToAsync(GameRef.From(game));
    }

    public void Dispose()
    {
        Adapter.Hint -= OnHint;
        foreach (var s in _subs) s.Dispose();
    }
}
