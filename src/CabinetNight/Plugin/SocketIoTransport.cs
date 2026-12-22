using System.Collections.Concurrent;
using System.Text.Json;
using CabinetNight.Infra;
using SocketIOClient;

namespace CabinetNight.Plugin;

public sealed class SocketIoTransport : IHyperHqLink, IAsyncDisposable
{
    readonly ILogger _log = Log.For("SocketIO");
    readonly ConcurrentDictionary<string, TaskCompletionSource<DataResult>> _pending = new();
    readonly string _pluginId;
    readonly string _challenge;
    readonly int _port;
    readonly string _dataDir;
    SocketIO? _io;
    string? _sessionToken;
    volatile bool _authed;
    int _discoveryDone;

    public event Action<string, JsonElement>? EventReceived;
    public Func<Task>? OnReady { get; set; }
    public bool IsConnected => _io?.Connected == true && _authed;

    public SocketIoTransport(int port, string pluginId, string challenge, string dataDir)
    {
        _port = port;
        _pluginId = pluginId;
        _challenge = challenge;
        _dataDir = dataDir;
    }

    public static SocketIoTransport? FromEnvironment(string dataDir)
    {
        var port = Environment.GetEnvironmentVariable("HYPERHQ_SOCKET_PORT");
        var id = Environment.GetEnvironmentVariable("HYPERHQ_PLUGIN_ID");
        var challenge = Environment.GetEnvironmentVariable("HYPERHQ_AUTH_CHALLENGE");
        if (!int.TryParse(port, out var p) || string.IsNullOrEmpty(challenge)) return null;
        return new SocketIoTransport(p, string.IsNullOrEmpty(id) ? "cabinet-night" : id, challenge, dataDir);
    }

    public async Task RunAsync(PluginHost host, CancellationToken ct)
    {
        var io = _io = new SocketIO(new Uri($"http://localhost:{_port}"), new SocketIOOptions
        {
            Reconnection = true,
            ReconnectionAttempts = 10,
        });

        io.OnConnected += async (_, _) =>
        {
            _log.LogInformation("Connected to HyperHQ on port {Port}", _port);
            object auth = _sessionToken is null
                ? new { pluginId = _pluginId, challenge = _challenge }
                : new { pluginId = _pluginId, sessionToken = _sessionToken };
            await SafeEmit("authenticate", auth);
        };
        io.OnDisconnected += (_, reason) =>
        {
            _authed = false;
            _log.LogWarning("Disconnected from HyperHQ: {Reason}", reason);
        };

        io.On("authenticated", async ctx =>
        {
            var msg = ctx.GetValue<JsonElement>(0);
            if (msg.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                if (msg.TryGetProperty("sessionToken", out var tok) && tok.ValueKind == JsonValueKind.String) _sessionToken = tok.GetString();
                _authed = true;
                _log.LogInformation("Authenticated with HyperHQ");
                await SafeEmit("subscribeEvents", new[] { "gameLaunched", "gameClosed" });
                if (OnReady is not null) _ = OnReady();
                if (Interlocked.Exchange(ref _discoveryDone, 1) == 0) _ = Task.Run(DiscoverAsync, ct);
            }
            else
            {
                _log.LogError("HyperHQ rejected authentication: {Msg}", msg.GetRawText());
            }
        });

        io.On("eventsSubscribed", ctx =>
        {
            _log.LogInformation("Subscribed to HyperHQ events: {Raw}", ctx.RawText);
            return Task.CompletedTask;
        });

        io.On("request", async ctx =>
        {
            var req = ctx.GetValue<JsonElement>(0);
            var id = req.TryGetProperty("id", out var idEl) ? idEl.Clone() : default;
            var method = req.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
            var data = req.TryGetProperty("data", out var d) ? d.Clone() : default;
            _ = Task.Run(async () =>
            {
                var response = await Protocol.DispatchAsync(host, id, method, data, _log);
                await SafeEmit("response", response);
            }, ct);
        });

        Func<IEventContext, Task> onData = ctx =>
        {
            var msg = ctx.GetValue<JsonElement>(0).Clone();
            var rid = msg.TryGetProperty("requestId", out var r) ? r.ToString() : null;
            if (rid is not null && _pending.TryRemove(rid, out var tcs))
            {
                var success = msg.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
                var data = msg.TryGetProperty("data", out var d) ? d : default;
                var err = msg.TryGetProperty("error", out var e) ? (e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText()) : null;
                tcs.TrySetResult(new DataResult(success, data, err, msg));
            }
            return Task.CompletedTask;
        };
        io.On("dataResponse", onData);
        io.On("data_response", onData);

        io.On("hyperHqEvent", ctx =>
        {
            var env = ctx.GetValue<JsonElement>(0).Clone();
            var type = env.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            try { EventReceived?.Invoke(type, env); }
            catch (Exception ex) { _log.LogError(ex, "event handler failed"); }
            return Task.CompletedTask;
        });

        await io.ConnectAsync(ct);
        await host.ShutdownRequested.Task.WaitAsync(ct);
        try { await io.DisconnectAsync(); } catch { }
    }

    async Task SafeEmit(string ev, object payload)
    {
        try
        {
            if (_io is not null) await _io.EmitAsync(ev, new[] { payload });
        }
        catch (Exception ex) { _log.LogWarning("emit {Event} failed: {Msg}", ev, ex.Message); }
    }

    public async Task<DataResult> RequestDataAsync(string method, object? parameters, CancellationToken ct = default)
    {
        if (!IsConnected) return new DataResult(false, default, "not connected", default);
        var requestId = "cn-" + Guid.NewGuid().ToString("N")[..12];
        var tcs = new TaskCompletionSource<DataResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = tcs;
        await SafeEmit("requestData", new { method, @params = parameters ?? new { }, requestId, sessionToken = _sessionToken });
        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
        catch (TimeoutException)
        {
            _pending.TryRemove(requestId, out _);
            return new DataResult(false, default, "timed out after 30 s", default);
        }
    }

    public Task StatusUpdateAsync(string status, string message) => SafeEmit("statusUpdate", new { status, message });

    async Task DiscoverAsync()
    {
        try
        {
            var systems = await RequestDataAsync("getSystems", new { });
            var raw = systems.Raw.ValueKind == JsonValueKind.Undefined ? "null" : systems.Raw.GetRawText();
            if (raw.Length > 256 * 1024) raw = raw[..(256 * 1024)];
            var dir = Path.Combine(_dataDir, "logs");
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "hyperhq-discovery.json"),
                $"{{\"capturedAt\":\"{DateTimeOffset.Now:O}\",\"getSystems\":{(raw.TrimStart().StartsWith('{') || raw.TrimStart().StartsWith('[') ? raw : JsonSerializer.Serialize(raw))}}}");
            _log.LogInformation("Recorded HyperHQ getSystems response for discovery ({Ok})", systems.Success);
        }
        catch (Exception ex) { _log.LogDebug("discovery failed: {Msg}", ex.Message); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_io is not null) { try { await _io.DisconnectAsync(); } catch { } _io.Dispose(); }
    }
}
