using System.Text.Json;
using CabinetNight.Config;
using CabinetNight.Domain;
using CabinetNight.Plugin;

namespace CabinetNight.Adapter;

public sealed class HyperHqEventAdapter : ManualHandoffAdapter
{
    readonly IHyperHqLink _link;
    readonly Func<AppSettings> _settings;
    readonly string _discoveryLog;
    volatile bool _cabinetReportsRunning;

    public HyperHqEventAdapter(IHyperHqLink link, Func<AppSettings> settings, ILogger log) : base(log)
    {
        _link = link;
        _settings = settings;
        _discoveryLog = Path.Combine(settings().DataDir, "logs", "hyperhq-events.jsonl");
        _link.EventReceived += OnEvent;
    }

    public bool CabinetReportsRunning => _cabinetReportsRunning;

    public override string Name => "hyperhq-events";
    public override AdapterCapabilities Capabilities => new(_settings().LaunchAssist == LaunchAssist.NavigateOnly, true, false);

    void OnEvent(string type, JsonElement raw)
    {
        AppendDiscovery(type, raw);
        switch (type)
        {
            case "gameLaunched":
                _cabinetReportsRunning = true;
                RaiseHint("launched", "HyperHQ reports a game launched.");
                break;
            case "gameClosed":
                _cabinetReportsRunning = false;
                RaiseHint("closed", "HyperHQ reports a game closed.");
                break;
        }
    }

    void AppendDiscovery(string type, JsonElement raw)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_discoveryLog)!);
            var fi = new FileInfo(_discoveryLog);
            if (fi.Exists && fi.Length > 2 * 1024 * 1024) File.Move(_discoveryLog, _discoveryLog + ".1", true);
            File.AppendAllText(_discoveryLog,
                JsonSerializer.Serialize(new { at = DateTimeOffset.Now, type, raw }) + Environment.NewLine);
        }
        catch (Exception ex) { Log.LogDebug("discovery log write failed: {Msg}", ex.Message); }
    }

    public override async Task<OpResult> NavigateToAsync(GameRef game, CancellationToken ct = default)
    {
        if (_settings().LaunchAssist != LaunchAssist.NavigateOnly)
            return OpResult.Fail("forbidden", "Send to wheel is off. Turn on Launch assist: navigate-only in the plugin settings.");
        if (_cabinetReportsRunning || await GetNowPlayingAsync(ct) is not null)
            return OpResult.Fail("busy", "A game is running. Send to wheel only works from the menu, so it never interrupts a run.");
        if (!_link.IsConnected)
            return OpResult.Fail("busy", "Not connected to HyperHQ.");

        var res = await _link.RequestDataAsync("navigateToGame",
            new Dictionary<string, object?> { ["systemName"] = game.System, ["gameName"] = game.RomName, ["name"] = game.Title }, ct);
        AppendDiscovery("navigateToGame.response", res.Raw);
        return res.Success
            ? OpResult.Success(message: $"Wheel moved to {game.Title}.")
            : OpResult.Fail("busy", $"HyperHQ couldn't find it on the wheel: {res.Error ?? "no details"}");
    }

    public override ValueTask DisposeAsync()
    {
        _link.EventReceived -= OnEvent;
        return base.DisposeAsync();
    }
}
