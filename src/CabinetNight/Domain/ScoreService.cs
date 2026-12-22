using System.Text.RegularExpressions;
using CabinetNight.Data;

namespace CabinetNight.Domain;

public sealed record ScoreDto(long Id, string GameId, string GameTitle, string Initials, long Score, bool Tonight, long CreatedAt, bool Mine);

public sealed partial class ScoreService(Db db, Catalog catalog, SessionService session)
{
    public const long MaxScore = 999_999_999_999;

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex InitialsRx();

    public static string? NormalizeInitials(string? s)
    {
        var x = (s ?? "").Trim().ToUpperInvariant();
        return InitialsRx().IsMatch(x) ? x : null;
    }

    public OpResult Submit(Guest guest, string? gameId, string? initials, long score)
    {
        var ini = NormalizeInitials(initials);
        if (ini is null) return OpResult.Fail("invalid", "Initials must be exactly three letters, A to Z.");
        if (score < 0 || score > MaxScore) return OpResult.Fail("invalid", "That score is out of range.");
        if (string.IsNullOrWhiteSpace(gameId)) return OpResult.Fail("invalid", "Pick a game for this score.");
        var game = catalog.Get(gameId);
        if (game is null) return OpResult.Fail("not_found", "That game isn't in the library.");

        db.Exec("INSERT INTO scores(game_id,initials,score,guest_id,session_id,created_at) VALUES($g,$i,$s,$u,$sess,$t)",
            ("$g", gameId), ("$i", ini), ("$s", score), ("$u", guest.Id), ("$sess", session.SessionId), ("$t", Db.Now()));
        var id = db.Long("SELECT last_insert_rowid()");
        var rank = db.Long("SELECT COUNT(*) FROM scores WHERE game_id=$g AND score>$s", ("$g", gameId), ("$s", score)) + 1;
        return OpResult.Success(new { id, rank, gameId }, rank == 1 ? $"New #1 on {game.Title}!" : $"Ranked #{rank} on {game.Title}.");
    }

    public IReadOnlyList<ScoreDto> TopForGame(string gameId, Guest? viewer, int limit = 10) => db.Query("""
        SELECT s.id, s.game_id, COALESCE(g.title, s.game_id), s.initials, s.score, s.session_id, s.created_at, s.guest_id
        FROM scores s LEFT JOIN games g ON g.id = s.game_id
        WHERE s.game_id = $g ORDER BY s.score DESC, s.created_at ASC LIMIT $n
        """, r => Map(r, viewer), ("$g", gameId), ("$n", Math.Clamp(limit, 1, 50)));

    public IReadOnlyList<ScoreDto> RecentTonight(Guest? viewer, int limit = 15) => db.Query("""
        SELECT s.id, s.game_id, COALESCE(g.title, s.game_id), s.initials, s.score, s.session_id, s.created_at, s.guest_id
        FROM scores s LEFT JOIN games g ON g.id = s.game_id
        WHERE s.session_id = $sess ORDER BY s.created_at DESC LIMIT $n
        """, r => Map(r, viewer), ("$sess", session.SessionId), ("$n", Math.Clamp(limit, 1, 50)));

    ScoreDto Map(Microsoft.Data.Sqlite.SqliteDataReader r, Guest? viewer) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4),
        r.GetString(5) == session.SessionId, r.GetInt64(6), viewer is not null && !r.IsDBNull(7) && r.GetString(7) == viewer.Id);

    public bool Delete(long id) => db.Exec("DELETE FROM scores WHERE id=$id", ("$id", id)) > 0;
}
