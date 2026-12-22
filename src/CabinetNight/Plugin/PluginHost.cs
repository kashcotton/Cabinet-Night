using System.Text.Json;
using CabinetNight.Config;
using CabinetNight.Infra;

namespace CabinetNight.Plugin;

public sealed class PluginHost(IHyperHqLink? link, Func<AppSettings> baseline)
{
    readonly ILogger _log = Log.For("Plugin");
    readonly SemaphoreSlim _gate = new(1, 1);
    CabinetApp? _app;

    public CabinetApp? App => _app;
    public TaskCompletionSource ShutdownRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static readonly IReadOnlyList<(string Id, string Label)> Actions =
    [
        ("show_join_info", "Show Join Info"),
        ("show_qr_on_cabinet", "Show QR on Cabinet"),
        ("rebuild_index", "Rebuild Index"),
        ("remote_start", "Start Remote Access"),
        ("remote_stop", "Stop Remote Access"),
        ("clear_queue", "Clear Queue"),
    ];

    public async Task<object?> HandleAsync(string method, JsonElement data)
    {
        switch (method)
        {
            case "initialize":
            {
                await _gate.WaitAsync();
                try
                {
                    var settings = Merge(data);
                    Log.Configure(settings.DataDir);
                    if (_app is null)
                    {
                        _app = new CabinetApp(settings, link);
                        await _app.StartAsync();
                    }
                    else await _app.ApplySettingsAsync(settings);
                    _log.LogInformation("Initialized. {Msg}", _app.JoinMessage());
                    return "initialized";
                }
                finally { _gate.Release(); }
            }

            case "updateSettings":
            {
                if (_app is null) return await HandleAsync("initialize", data);
                await _gate.WaitAsync();
                try { await _app.ApplySettingsAsync(Merge(data)); return "ok"; }
                finally { _gate.Release(); }
            }

            case "test":
                return _app is { IsRunning: true };

            case "execute":
                return await ExecuteAsync(data.ValueKind == JsonValueKind.Object && data.TryGetProperty("action", out var a)
                    ? a.GetString() ?? "" : "");

            case "shutdown":
            {
                await _gate.WaitAsync();
                try
                {
                    if (_app is not null) await _app.DisposeAsync();
                    _app = null;
                }
                finally { _gate.Release(); }
                ShutdownRequested.TrySetResult();
                return "ok";
            }

            default:
                throw new PluginException($"Unknown method '{method}'.");
        }
    }

    async Task<object> ExecuteAsync(string action)
    {
        var app = _app ?? throw new PluginException("Cabinet Night isn't running yet. Check the plugin settings.");
        switch (action)
        {
            case "show_join_info":
            case "":
            case "default":
            {
                var j = app.GetJoinInfo();
                return new
                {
                    success = true,
                    action = "show_join_info",
                    message = app.JoinMessage(),
                    lanUrl = j.LanUrls[0].Split('#')[0],
                    pin = j.Pin,
                    hostConsole = j.LanUrls[0].Split('#')[0].TrimEnd('/') + "/host",
                    hostPin = j.HostPin,
                    remoteUrl = j.RemoteUrl,
                    remoteCode = j.RemoteUp ? j.RemotePin : null,
                    qrImage = Path.Combine(app.Settings.DataDir, "join-qr.png"),
                };
            }
            case "show_qr_on_cabinet":
            {
                var why = app.Popup.Show(force: true);
                return new { success = why is null, action, message = why ?? "Showing the join QR on the cabinet." };
            }
            case "rebuild_index":
                _ = app.Indexer.StartInBackground();
                return new { success = true, action, message = "Re-indexing in the background." };
            case "remote_start":
            {
                var r = await app.SetRemoteAsync(true);
                return new { success = r.Ok, action, message = r.Message, remoteUrl = app.GetJoinInfo().RemoteJoinUrl };
            }
            case "remote_stop":
            {
                var r = await app.SetRemoteAsync(false);
                return new { success = r.Ok, action, message = r.Message };
            }
            case "clear_queue":
            {
                var n = app.Queue.Clear();
                app.Hub.Broadcast("state", "queue", "votes");
                return new { success = true, action, message = $"Cleared {n} pick(s)." };
            }
            default:
                throw new PluginException($"Unknown action '{action}'.");
        }
    }

    AppSettings Merge(JsonElement data)
    {
        var settingsEl = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("settings", out var s) ? s : data;
        return AppSettings.From(AppSettings.FromJson(settingsEl), baseline());
    }
}

public sealed class PluginException(string message) : Exception(message);
