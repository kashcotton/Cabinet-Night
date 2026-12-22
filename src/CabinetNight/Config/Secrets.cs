using System.Security.Cryptography;
using System.Text.Json;

namespace CabinetNight.Config;

public sealed class Secrets
{
    public string RoomPin { get; private set; } = "";
    public string HostPin { get; private set; } = "";
    public string RemotePin { get; private set; } = "";
    public string DisplayKey { get; private set; } = "";

    const string RemoteAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static Secrets Load(AppSettings s)
    {
        Directory.CreateDirectory(s.DataDir);
        var path = Path.Combine(s.DataDir, "secrets.json");
        Dictionary<string, string> stored = new();
        try
        {
            if (File.Exists(path))
                stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new();
        }
        catch { }

        string Pick(string configured, string key, Func<string> gen)
        {
            if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
            if (stored.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
            return stored[key] = gen();
        }

        var x = new Secrets
        {
            RoomPin = Pick(s.RoomPin, "roomPin", () => Digits(4)),
            HostPin = Pick(s.HostPin, "hostPin", () => Digits(6)),
            RemotePin = Pick(s.RemotePin, "remotePin", () => Code(8)),
            DisplayKey = Pick("", "displayKey", () => Code(20)),
        };
        File.WriteAllText(path, JsonSerializer.Serialize(stored));
        return x;
    }

    public string RotateRemotePin(AppSettings s) => RemotePin = Store(s, "remotePin", Code(8));

    public string RotateDisplayKey(AppSettings s) => DisplayKey = Store(s, "displayKey", Code(20));

    static string Store(AppSettings s, string key, string value)
    {
        var path = Path.Combine(s.DataDir, "secrets.json");
        Dictionary<string, string> stored = new();
        try { stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new(); } catch { }
        stored[key] = value;
        File.WriteAllText(path, JsonSerializer.Serialize(stored));
        return value;
    }

    static string Digits(int n) => string.Concat(Enumerable.Range(0, n).Select(_ => (char)('0' + RandomNumberGenerator.GetInt32(10))));
    static string Code(int n) => string.Concat(Enumerable.Range(0, n).Select(_ => RemoteAlphabet[RandomNumberGenerator.GetInt32(RemoteAlphabet.Length)]));

    public static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(a.Trim().ToUpperInvariant()),
            System.Text.Encoding.UTF8.GetBytes(b.Trim().ToUpperInvariant()));
}
