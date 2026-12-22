using System.Text.Json;

namespace CabinetNight.Plugin;

public sealed record DataResult(bool Success, JsonElement Data, string? Error, JsonElement Raw);

public interface IHyperHqLink
{
    bool IsConnected { get; }

    Task<DataResult> RequestDataAsync(string method, object? parameters, CancellationToken ct = default);

    Task StatusUpdateAsync(string status, string message);

    event Action<string, JsonElement>? EventReceived;
}
