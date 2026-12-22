using System.Text.Json;
using CabinetNight.Infra;

namespace CabinetNight.Plugin;

public static class StdioTransport
{
    public static async Task RunAsync(PluginHost host, CancellationToken ct)
    {
        var log = Log.For("Stdio");
        var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true, NewLine = "\n" };
        var writeLock = new SemaphoreSlim(1, 1);
        using var stdin = new StreamReader(Console.OpenStandardInput());

        async Task Write(object msg)
        {
            var line = JsonSerializer.Serialize(msg, Protocol.Json);
            await writeLock.WaitAsync();
            try { await stdout.WriteLineAsync(line); }
            finally { writeLock.Release(); }
        }

        while (!ct.IsCancellationRequested)
        {
            var line = await stdin.ReadLineAsync(ct);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonElement req;
            try { req = JsonDocument.Parse(line).RootElement.Clone(); }
            catch (JsonException) { log.LogWarning("ignoring non-JSON stdin line"); continue; }

            var id = req.TryGetProperty("id", out var idEl) ? idEl.Clone() : default;
            var method = req.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
            var data = req.TryGetProperty("data", out var d) ? d.Clone() : default;

            if (method == "shutdown")
            {
                await Write(await Protocol.DispatchAsync(host, id, method, data, log));
                return;
            }
            _ = Task.Run(async () => await Write(await Protocol.DispatchAsync(host, id, method, data, log)), ct);
        }

        await host.HandleAsync("shutdown", default);
    }
}

public static class Protocol
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task<object> DispatchAsync(PluginHost host, JsonElement id, string method, JsonElement data, ILogger log)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            var result = await host.HandleAsync(method, data);
            return new Dictionary<string, object?> { ["id"] = id, ["type"] = "response", ["data"] = result, ["timestamp"] = ts };
        }
        catch (Exception ex)
        {
            if (ex is not PluginException) log.LogError(ex, "{Method} failed", method);
            return new Dictionary<string, object?>
            {
                ["id"] = id, ["type"] = "error",
                ["error"] = new { message = ex.Message, recoverable = true },
                ["timestamp"] = ts,
            };
        }
    }
}
