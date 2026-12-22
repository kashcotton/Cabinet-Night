using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using CabinetNight.Domain;

namespace CabinetNight.Server;

public sealed class StateHub(ILogger log)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    sealed class Conn(WebSocket ws, Guest guest, bool remote)
    {
        public WebSocket Ws { get; } = ws;
        public Guest Guest { get; set; } = guest;
        public bool Remote { get; } = remote;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
    }

    readonly ConcurrentDictionary<Guid, Conn> _conns = new();
    const int MaxSocketsPerGuest = 4;
    readonly object _flushGate = new();
    HashSet<string> _pending = new();
    bool _scheduled;

    public Func<string, Guest, bool, object?> Build { get; set; } = (_, _, _) => null;

    public int Count(bool? remote = null) => remote is null ? _conns.Count : _conns.Values.Count(c => c.Remote == remote);

    public async Task RunAsync(WebSocket ws, Guest guest, bool remote, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var conn = new Conn(ws, guest, remote);
        if (_conns.Values.Count(c => c.Guest.Id == guest.Id) >= MaxSocketsPerGuest)
        {
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Too many open tabs.", ct);
            return;
        }
        _conns[id] = conn;
        try
        {
            foreach (var kind in new[] { "state", "queue", "votes", "scores" })
                await SendAsync(conn, kind, ct);

            var buf = new byte[1024];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.MessageType == WebSocketMessageType.Text && r.Count < 64 &&
                    Encoding.UTF8.GetString(buf, 0, r.Count).Contains("\"ping\""))
                    await SendRawAsync(conn, "{\"type\":\"pong\"}", ct);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        finally
        {
            _conns.TryRemove(id, out _);
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
            }
        }
    }

    public void Broadcast(params string[] kinds)
    {
        lock (_flushGate)
        {
            foreach (var k in kinds) _pending.Add(k);
            if (_scheduled) return;
            _scheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(60);
            HashSet<string> kindsNow;
            lock (_flushGate) { kindsNow = _pending; _pending = new(); _scheduled = false; }
            var order = new[] { "state", "queue", "votes", "scores" }.Where(kindsNow.Contains).ToArray();
            await Task.WhenAll(_conns.Values.Select(async c =>
            {
                foreach (var k in order) await SendAsync(c, k, CancellationToken.None);
            }));
        });
    }

    public IReadOnlyList<(Guest Guest, int Tabs)> Connected() =>
        _conns.Values.GroupBy(c => c.Guest.Id).Select(g => (g.First().Guest, g.Count())).ToList();

    public async Task CloseGuestAsync(string guestId, string reason)
    {
        foreach (var (id, c) in _conns.ToArray())
        {
            if (c.Guest.Id != guestId) continue;
            _conns.TryRemove(id, out _);
            try
            {
                await SendRawAsync(c, JsonSerializer.Serialize(new { type = "closed", data = new { reason } }, Json), CancellationToken.None);
                await c.Ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, reason, CancellationToken.None);
            }
            catch { }
        }
    }

    public void UpdateGuest(Guest g)
    {
        foreach (var c in _conns.Values.Where(c => c.Guest.Id == g.Id)) c.Guest = g;
    }

    public async Task CloseAllAsync(bool remoteOnly, string reason)
    {
        foreach (var (id, c) in _conns.ToArray())
        {
            if (remoteOnly && !c.Remote) continue;
            _conns.TryRemove(id, out _);
            try
            {
                await SendRawAsync(c, JsonSerializer.Serialize(new { type = "closed", data = new { reason } }, Json), CancellationToken.None);
                await c.Ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, reason, CancellationToken.None);
            }
            catch { }
        }
    }

    async Task SendAsync(Conn c, string kind, CancellationToken ct)
    {
        object? data;
        try { data = Build(kind, c.Guest, c.Remote); }
        catch (Exception ex) { log.LogError(ex, "building {Kind} failed", kind); return; }
        if (data is null) return;
        await SendRawAsync(c, JsonSerializer.Serialize(new { type = kind, data }, Json), ct);
    }

    async Task SendRawAsync(Conn c, string json, CancellationToken ct)
    {
        if (c.Ws.State != WebSocketState.Open) return;
        await c.SendLock.WaitAsync(ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await c.Ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, timeout.Token);
        }
        catch { }
        finally { c.SendLock.Release(); }
    }
}
