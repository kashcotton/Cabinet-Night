using System.Reflection;
using Microsoft.Data.Sqlite;

namespace CabinetNight.Data;

public sealed class Db : IDisposable
{
    readonly SqliteConnection _conn;
    readonly object _gate = new();
    readonly Dictionary<string, string?> _kv = new();
    SqliteTransaction? _tx;
    long _version;

    public long Version => Interlocked.Read(ref _version);

    public Db(string pathOrMemory)
    {
        var cs = pathOrMemory == ":memory:"
            ? "Data Source=:memory:"
            : new SqliteConnectionStringBuilder { DataSource = pathOrMemory, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        if (pathOrMemory != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pathOrMemory))!);
        _conn = new SqliteConnection(cs);
        _conn.Open();
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("CabinetNight.Schema.sql")
                      ?? throw new InvalidOperationException("schema resource missing");
        using var r = new StreamReader(s);
        Exec(r.ReadToEnd());
    }

    SqliteCommand Cmd(string sql, (string, object?)[] ps)
    {
        var c = _conn.CreateCommand();
        c.CommandText = sql;
        c.Transaction = _tx;
        foreach (var (k, v) in ps) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return c;
    }

    public int Exec(string sql, params (string, object?)[] ps)
    {
        lock (_gate)
        {
            using var c = Cmd(sql, ps);
            try { return c.ExecuteNonQuery(); }
            finally
            {
                Interlocked.Increment(ref _version);
                if (sql.Contains(" kv", StringComparison.Ordinal)) _kv.Clear();
            }
        }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] ps)
    {
        lock (_gate)
        {
            using var c = Cmd(sql, ps);
            using var r = c.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    public T? One<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] ps) =>
        Query(sql, map, ps) is { Count: > 0 } l ? l[0] : default;

    public object? Scalar(string sql, params (string, object?)[] ps)
    {
        lock (_gate) { using var c = Cmd(sql, ps); var v = c.ExecuteScalar(); return v is DBNull ? null : v; }
    }

    public long Long(string sql, params (string, object?)[] ps) => Convert.ToInt64(Scalar(sql, ps) ?? 0L);

    public T Tx<T>(Func<T> body)
    {
        lock (_gate)
        {
            if (_tx is not null) return body();
            _tx = _conn.BeginTransaction();
            try
            {
                var result = body();
                _tx.Commit();
                return result;
            }
            catch
            {
                _tx.Rollback();
                _kv.Clear();
                Interlocked.Increment(ref _version);
                throw;
            }
            finally
            {
                _tx.Dispose();
                _tx = null;
            }
        }
    }

    public void Tx(Action body) => Tx(() => { body(); return 0; });

    public string? Get(string key)
    {
        lock (_gate)
        {
            if (_kv.TryGetValue(key, out var cached)) return cached;
            var value = Scalar("SELECT value FROM kv WHERE key=$k", ("$k", key)) as string;
            _kv[key] = value;
            return value;
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            Exec("INSERT INTO kv(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$k", key), ("$v", value));
            _kv[key] = value;
        }
    }

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void Dispose() { lock (_gate) _conn.Dispose(); }
}

static class ReaderExt
{
    public static string? Str(this SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }
    public static long Lng(this SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? 0 : r.GetInt64(i);
    }
    public static long? LngN(this SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetInt64(i);
    }
}
