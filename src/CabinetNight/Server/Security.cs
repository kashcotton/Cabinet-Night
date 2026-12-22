using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CabinetNight.Data;
using CabinetNight.Domain;

namespace CabinetNight.Server;

public sealed class GuestService(Db db)
{
    readonly ConcurrentDictionary<string, Guest> _byHash = new();

    public (Guest Guest, string Token) Create(string? name, bool remote)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var clean = Distinct(CleanName(name) ?? $"Player {db.Long("SELECT COUNT(*) FROM guests") + 1}", null);
        var now = Db.Now();
        db.Exec("INSERT INTO guests(id,name,token_hash,remote,is_host,created_at,last_seen) VALUES($id,$n,$h,$r,0,$t,$t)",
            ("$id", id), ("$n", clean), ("$h", Hash(token)), ("$r", remote ? 1 : 0), ("$t", now));
        var g = new Guest(id, clean, remote, false);
        _byHash[Hash(token)] = g;
        return (g, token);
    }

    public Guest? ByToken(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        var h = Hash(token);
        if (_byHash.TryGetValue(h, out var g)) return g;
        g = db.One("SELECT id,name,remote,is_host FROM guests WHERE token_hash=$h AND revoked=0",
            r => new Guest(r.GetString(0), r.GetString(1), r.GetInt64(2) == 1, r.GetInt64(3) == 1), ("$h", h));
        if (g is not null) _byHash[h] = g;
        return g;
    }

    public Guest? Rename(Guest g, string? name)
    {
        var clean = CleanName(name);
        if (clean is null) return null;
        clean = Distinct(clean, g.Id);
        db.Exec("UPDATE guests SET name=$n WHERE id=$id", ("$n", clean), ("$id", g.Id));
        Refresh(g.Id);
        return g with { Name = clean };
    }

    string Distinct(string name, string? selfId)
    {
        var since = Db.Now() - (long)TimeSpan.FromHours(20).TotalMilliseconds;
        var taken = db.Query("SELECT name FROM guests WHERE revoked=0 AND last_seen>=$t AND id<>$id",
                r => r.GetString(0), ("$t", since), ("$id", selfId ?? ""))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(name)) return name;
        for (var n = 2; ; n++)
        {
            var suffix = " " + n;
            var candidate = (name.Length + suffix.Length > 16 ? name[..(16 - suffix.Length)] : name) + suffix;
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    public void PromoteHost(Guest g)
    {
        if (g.Remote) throw new InvalidOperationException("remote guests can never be host");
        db.Exec("UPDATE guests SET is_host=1 WHERE id=$id", ("$id", g.Id));
        Refresh(g.Id);
    }

    public bool Revoke(string id)
    {
        var n = db.Exec("UPDATE guests SET revoked=1 WHERE id=$id AND is_host=0 AND revoked=0", ("$id", id));
        Refresh(id);
        return n > 0;
    }

    public int RevokeAllRemote()
    {
        var n = db.Exec("UPDATE guests SET revoked=1 WHERE remote=1 AND revoked=0");
        foreach (var kv in _byHash.Where(kv => kv.Value.Remote).ToList()) _byHash.TryRemove(kv.Key, out _);
        return n;
    }

    void Refresh(string id)
    {
        foreach (var kv in _byHash.Where(kv => kv.Value.Id == id).ToList()) _byHash.TryRemove(kv.Key, out _);
    }

    public int Count(bool? remote = null) => (int)db.Long(remote is null
        ? "SELECT COUNT(*) FROM guests WHERE revoked=0"
        : $"SELECT COUNT(*) FROM guests WHERE revoked=0 AND remote={(remote.Value ? 1 : 0)}");

    internal static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var s = new string(name.Where(c => !char.IsControl(c) && c is not '<' and not '>').ToArray()).Trim();
        if (s.Length > 16) s = s[..16];
        return s.Length == 0 ? null : s;
    }
}

public sealed class FailTracker(int maxFails, TimeSpan window, TimeSpan lockFor, Func<DateTimeOffset>? clock = null, TimeSpan? maxLock = null)
{
    const int MaxKeys = 4096;
    static readonly TimeSpan StrikeMemory = TimeSpan.FromHours(24);

    sealed class State
    {
        public readonly List<DateTimeOffset> Fails = new();
        public DateTimeOffset LockedUntil;
        public int Strikes;
        public DateTimeOffset LastStrike;
    }

    readonly Dictionary<string, State> _s = new();
    readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    readonly TimeSpan _maxLock = maxLock ?? lockFor;

    public bool IsLocked(string key, out TimeSpan remaining)
    {
        lock (_s)
        {
            remaining = TimeSpan.Zero;
            if (!_s.TryGetValue(key, out var st)) return false;
            var left = st.LockedUntil - _now();
            if (left <= TimeSpan.Zero) return false;
            remaining = left;
            return true;
        }
    }

    public bool Fail(string key)
    {
        lock (_s)
        {
            var now = _now();
            if (!_s.TryGetValue(key, out var st))
            {
                if (_s.Count >= MaxKeys) Prune(now);
                _s[key] = st = new State();
            }
            st.Fails.Add(now);
            st.Fails.RemoveAll(t => now - t > window);
            if (st.Fails.Count < maxFails) return false;
            st.Fails.Clear();
            if (now - st.LastStrike > StrikeMemory) st.Strikes = 0;
            st.Strikes++;
            st.LastStrike = now;
            var ticks = Math.Min(_maxLock.Ticks, lockFor.Ticks * (1L << Math.Min(st.Strikes - 1, 20)));
            st.LockedUntil = now + TimeSpan.FromTicks(ticks);
            return true;
        }
    }

    void Prune(DateTimeOffset now)
    {
        foreach (var key in _s.Where(kv => kv.Value.LockedUntil <= now && now - kv.Value.LastStrike > StrikeMemory
                                           && kv.Value.Fails.All(t => now - t > window)).Select(kv => kv.Key).ToList())
            _s.Remove(key);
        if (_s.Count < MaxKeys) return;
        foreach (var key in _s.Where(kv => kv.Value.LockedUntil <= now).OrderBy(kv => kv.Value.Fails.LastOrDefault())
                     .Take(_s.Count - MaxKeys / 2).Select(kv => kv.Key).ToList())
            _s.Remove(key);
    }

    public int Count { get { lock (_s) return _s.Count; } }
    public void Success(string key) { lock (_s) _s.Remove(key); }
    public void Reset() { lock (_s) _s.Clear(); }
}

public sealed class RateLimiter(Func<DateTimeOffset>? clock = null)
{
    public sealed record Rule(double Burst, double PerSecond);

    public static readonly IReadOnlyDictionary<string, Rule> Rules = new Dictionary<string, Rule>
    {
        ["join"] = new(5, 5 / 60.0),
        ["queue_add"] = new(3, 1 / 15.0),
        ["vote"] = new(10, 1),
        ["score"] = new(4, 1 / 20.0),
        ["search"] = new(20, 4),
        ["host"] = new(30, 5),
        ["setup"] = new(2, 1 / 4.0),
        ["any"] = new(120, 10),
    };

    const int MaxKeys = 20_000;
    readonly ConcurrentDictionary<string, (double Tokens, DateTimeOffset At)> _b = new();
    readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);

    public int Count => _b.Count;

    public bool TryTake(string bucket, string key)
    {
        var rule = Rules[bucket];
        var now = _now();
        if (_b.Count >= MaxKeys) Prune(now);
        var ok = false;
        _b.AddOrUpdate(bucket + "|" + key,
            _ => { ok = true; return (rule.Burst - 1, now); },
            (_, st) =>
            {
                var tokens = Math.Min(rule.Burst, st.Tokens + (now - st.At).TotalSeconds * rule.PerSecond);
                if (tokens >= 1) { ok = true; return (tokens - 1, now); }
                ok = false;
                return (tokens, now);
            });
        return ok;
    }

    void Prune(DateTimeOffset now)
    {
        foreach (var kv in _b)
            if (now - kv.Value.At > TimeSpan.FromMinutes(10)) _b.TryRemove(kv.Key, out _);
        if (_b.Count < MaxKeys) return;
        foreach (var key in _b.OrderBy(kv => kv.Value.At).Take(_b.Count - MaxKeys / 2).Select(kv => kv.Key).ToList())
            _b.TryRemove(key, out _);
    }
}

public static class NetUtil
{
    public static bool IsPrivateOrLoopback(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                   || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                   || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254)
                   || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC || ip.IsIPv6LinkLocal;
        }
        return false;
    }

    public static bool IsLoopback(IPAddress? ip) =>
        ip is not null && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);

    public static IReadOnlyList<IPAddress> LanAddresses()
    {
        var list = new List<(IPAddress Ip, int Score)>();
        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
            System.Net.NetworkInformation.IPInterfaceProperties props;
            try { props = ni.GetIPProperties(); } catch { continue; }
            var hasGw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            var name = (ni.Name + " " + ni.Description).ToLowerInvariant();
            var virt = name.Contains("virtual") || name.Contains("vmware") || name.Contains("hyper-v") || name.Contains("vethernet")
                       || name.Contains("docker") || name.Contains("utun") || name.Contains("tailscale") || name.Contains("bridge");
            foreach (var ua in props.UnicastAddresses)
            {
                var ip = ua.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip) || !IsPrivateOrLoopback(ip)) continue;
                var b = ip.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue;
                list.Add((ip, (hasGw ? 2 : 0) + (virt ? 0 : 1) + (b[0] == 192 ? 1 : 0)));
            }
        }
        return list.OrderByDescending(x => x.Score).Select(x => x.Ip).Distinct().ToList();
    }
}
