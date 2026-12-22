using CabinetNight.Data;
using Microsoft.Data.Sqlite;

namespace CabinetNight.Domain;

public sealed record Guest(string Id, string Name, bool Remote, bool IsHost);

public sealed record GameDto(
    string Id, string System, string Name, string Title, string? Year, string? Manufacturer, string? Genre,
    string? Players, string? Wheel, string? Art, string? Video);

public sealed record SystemDto(string Name, int Games);

public sealed record OpResult(bool Ok, string? Error = null, string? Message = null, object? Data = null)
{
    public static OpResult Success(object? data = null, string? message = null) => new(true, null, message, data);
    public static OpResult Fail(string error, string message) => new(false, error, message);

    public int HttpStatus => Ok ? 200 : Error switch
    {
        "not_found" => 404,
        "forbidden" or "host_only" => 403,
        "invalid" => 400,
        "rate_limited" => 429,
        _ => 409,
    };
}

public sealed class Catalog(Db db)
{
    const string Cols = "id,system,name,title,year,manufacturer,genre,players,wheel,art,video";

    public static GameDto Map(SqliteDataReader r, bool includeVideo = true) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.Str("year"), r.Str("manufacturer"), r.Str("genre"), r.Str("players"),
        Url(r.Str("wheel")), Url(r.Str("art")), includeVideo ? Url(r.Str("video")) : null);

    static string? Url(string? rel) => string.IsNullOrEmpty(rel) ? null : "/media/" + rel;

    public IReadOnlyList<SystemDto> Systems() =>
        db.Query("SELECT name, game_count FROM systems WHERE game_count>0 ORDER BY name COLLATE NOCASE",
            r => new SystemDto(r.GetString(0), r.GetInt32(1)));

    public GameDto? Get(string id, bool includeVideo = true) =>
        db.One($"SELECT {Cols} FROM games WHERE id=$id", r => Map(r, includeVideo), ("$id", id));

    public (IReadOnlyList<GameDto> Items, long Total) Search(string? q, string? system, int limit, int offset, bool includeVideo)
    {
        limit = Math.Clamp(limit, 1, 100);
        offset = Math.Clamp(offset, 0, 100_000);
        var where = new List<string>();
        var ps = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(system))
        {
            where.Add("system = $sys COLLATE NOCASE");
            ps.Add(("$sys", system.Trim()));
        }
        var tokens = (q ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6).ToArray();
        for (var i = 0; i < tokens.Length; i++)
        {
            where.Add($"search LIKE $t{i} ESCAPE '\\'");
            ps.Add(($"$t{i}", "%" + EscapeLike(tokens[i]) + "%"));
        }
        var w = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";
        var first = tokens.Length > 0 ? tokens[0] : "";
        ps.Add(("$prefix", EscapeLike(first) + "%"));

        var total = db.Long($"SELECT COUNT(*) FROM games {w}", ps.Where(p => p.Item1 != "$prefix").ToArray());
        var items = db.Query(
            $"SELECT {Cols} FROM games {w} ORDER BY (lower(title) LIKE $prefix ESCAPE '\\') DESC, title COLLATE NOCASE LIMIT {limit} OFFSET {offset}",
            r => Map(r, includeVideo), ps.ToArray());
        return (items, total);
    }

    static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
