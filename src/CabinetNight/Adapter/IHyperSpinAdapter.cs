using CabinetNight.Domain;

namespace CabinetNight.Adapter;

public sealed record GameRef(string Id, string System, string RomName, string Title)
{
    public static GameRef From(GameDto g) => new(g.Id, g.System, g.Name, g.Title);
}

public sealed record NowPlayingInfo(GameRef? Game, long StartedAt, string Source);

public sealed record LaunchRequestResult(bool Accepted, string Mode, string Message);

public sealed record SessionEndInfo(GameRef? Game, string Reason);

public sealed record AdapterHint(string Id, string Kind, string Message, long At);

public sealed record AdapterCapabilities(bool CanNavigate, bool ReportsCabinetEvents, bool StartsGamesItself);

public interface IHyperSpinAdapter : IAsyncDisposable
{
    string Name { get; }
    AdapterCapabilities Capabilities { get; }

    Task<NowPlayingInfo?> GetNowPlayingAsync(CancellationToken ct = default);

    Task<LaunchRequestResult> RequestLaunchAsync(GameRef game, CancellationToken ct = default);

    IDisposable OnSessionEnd(Func<SessionEndInfo, Task> handler);

    IDisposable OnSessionStart(Func<NowPlayingInfo, Task> handler);

    Task HostConfirmedStartAsync(GameRef game);

    Task HostConfirmedEndAsync(string reason);

    event Action<AdapterHint>? Hint;

    Task<OpResult> NavigateToAsync(GameRef game, CancellationToken ct = default);
}
