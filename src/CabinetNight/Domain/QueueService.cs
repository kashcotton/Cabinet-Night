using CabinetNight.Config;
using CabinetNight.Data;

namespace CabinetNight.Domain;

public sealed record QueueRow(
    long Id, string GameId, string GuestId, string GuestName, bool GuestRemote, string Status, double Pos,
    long AddedAt, long? StartedAt, int Votes, int Crew = 0);

public sealed record PlayerDto(int Slot, string Name, bool Mine, bool Remote);

public sealed record QueueItemDto(
    long Id, int Position, string Status, GameDto Game, string AddedBy, bool AddedByRemote,
    int Votes, bool MyVote, bool Mine, long AddedAt, long? StartedAt,
    IReadOnlyList<PlayerDto> Players, int MaxPlayers, bool Joined);

public sealed record QueueSnapshot(QueueItemDto? NowPlaying, QueueItemDto? Ready, IReadOnlyList<QueueItemDto> Upcoming);

public sealed class QueueService(Db db, Catalog catalog, SessionService session, Func<AppSettings> settings)
{
    static readonly string[] Active = ["queued", "ready", "playing"];

    internal List<QueueRow> ActiveRows() => db.Query("""
        SELECT q.id, q.game_id, q.guest_id, COALESCE(g.name,'?') AS guest_name, COALESCE(g.remote,0) AS remote,
               q.status, q.pos, q.added_at, q.started_at,
               (SELECT COUNT(*) FROM votes v WHERE v.queue_id = q.id) AS votes,
               (SELECT COUNT(*) FROM queue_players p WHERE p.queue_id = q.id) AS crew
        FROM queue q LEFT JOIN guests g ON g.id = q.guest_id
        WHERE q.session_id = $s AND q.status IN ('queued','ready','playing')
        """,
        r => new QueueRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4) == 1, r.GetString(5),
            r.GetDouble(6), r.GetInt64(7), r.LngN("started_at"), r.GetInt32(9), r.GetInt32(10)),
        ("$s", session.SessionId));

    Dictionary<string, long> LastServedByGuest() => db.Query("""
        SELECT guest_id, MAX(COALESCE(started_at, ended_at, added_at)) FROM queue
        WHERE session_id = $s AND status IN ('ready','playing','done') GROUP BY guest_id
        """, r => (r.GetString(0), r.GetInt64(1)), ("$s", session.SessionId)).ToDictionary(x => x.Item1, x => x.Item2);

    public static List<QueueRow> Order(IEnumerable<QueueRow> queued, QueueMode mode, IReadOnlyDictionary<string, long> lastServed)
    {
        var items = queued.Where(r => r.Status == "queued").ToList();
        switch (mode)
        {
            case QueueMode.HostLock:
                return items.OrderBy(r => r.Pos).ThenBy(r => r.AddedAt).ThenBy(r => r.Id).ToList();

            case QueueMode.RoundRobin:
                var perGuest = items
                    .GroupBy(r => r.GuestId)
                    .Select(g => new
                    {
                        Guest = g.Key,
                        Picks = g.OrderByDescending(r => r.Votes).ThenBy(r => r.AddedAt).ThenBy(r => r.Id).ToList(),
                        LastServed = lastServed.TryGetValue(g.Key, out var t) ? t : 0L,
                        FirstAdded = g.Min(r => r.AddedAt),
                    })
                    .OrderBy(g => g.LastServed).ThenBy(g => g.FirstAdded).ThenBy(g => g.Guest, StringComparer.Ordinal)
                    .ToList();
                var result = new List<QueueRow>(items.Count);
                for (var round = 0; result.Count < items.Count; round++)
                    foreach (var g in perGuest)
                        if (round < g.Picks.Count) result.Add(g.Picks[round]);
                return result;

            default:
                return items.OrderByDescending(r => r.Votes + r.Crew).ThenBy(r => r.AddedAt).ThenBy(r => r.Id).ToList();
        }
    }

    public static int MaxPlayers(string? players)
    {
        if (string.IsNullOrWhiteSpace(players)) return 2;
        var counts = System.Text.RegularExpressions.Regex.Matches(players, @"\d+")
            .Select(m => int.TryParse(m.Value, out var n) ? n : 0)
            .Where(n => n is > 0 and <= 8)
            .ToList();
        return counts.Count == 0 ? 2 : counts.Max();
    }

    Dictionary<long, List<(string GuestId, string Name, bool Remote)>> CrewFor(IEnumerable<long> queueIds)
    {
        var ids = queueIds.ToList();
        var result = new Dictionary<long, List<(string, string, bool)>>();
        if (ids.Count == 0) return result;
        foreach (var (qid, gid, name, remote) in db.Query($"""
            SELECT p.queue_id, p.guest_id, COALESCE(g.name,'?'), COALESCE(g.remote,0)
            FROM queue_players p LEFT JOIN guests g ON g.id = p.guest_id
            WHERE p.queue_id IN ({string.Join(",", ids)})
            ORDER BY p.joined_at, p.rowid
            """, r => (r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3) == 1)))
        {
            if (!result.TryGetValue(qid, out var list)) result[qid] = list = new();
            list.Add((gid, name, remote));
        }
        return result;
    }

    public IReadOnlyList<string> PlayerNames(QueueRow row)
    {
        var names = new List<string> { row.GuestName };
        if (CrewFor([row.Id]).TryGetValue(row.Id, out var crew)) names.AddRange(crew.Select(c => c.Name));
        return names;
    }

    public List<QueueRow> OrderedUpcoming()
    {
        var rows = ActiveRows();
        return Order(rows, session.Mode, LastServedByGuest());
    }

    sealed record Core(
        long Version, QueueMode Mode, QueueRow? Playing, QueueRow? Ready, List<QueueRow> Upcoming,
        Dictionary<long, List<(string GuestId, string Name, bool Remote)>> Crews,
        Dictionary<long, HashSet<string>> Voters, Dictionary<string, GameDto> Games);

    readonly object _coreGate = new();
    Core? _core;

    Core Current()
    {
        var version = db.Version;
        var mode = session.Mode;
        var core = _core;
        if (core is not null && core.Version == version && core.Mode == mode) return core;
        lock (_coreGate)
        {
            core = _core;
            if (core is not null && core.Version == version && core.Mode == mode) return core;
            var rows = ActiveRows();
            var ids = rows.Select(r => r.Id).ToList();
            var voters = new Dictionary<long, HashSet<string>>();
            if (ids.Count > 0)
                foreach (var (qid, gid) in db.Query($"SELECT queue_id, guest_id FROM votes WHERE queue_id IN ({string.Join(",", ids)})",
                             r => (r.GetInt64(0), r.GetString(1))))
                {
                    if (!voters.TryGetValue(qid, out var set)) voters[qid] = set = new();
                    set.Add(gid);
                }
            var games = new Dictionary<string, GameDto>();
            foreach (var gameId in rows.Select(r => r.GameId).Distinct())
                games[gameId] = catalog.Get(gameId, includeVideo: true)
                    ?? new GameDto(gameId, "?", gameId, "(missing from library)", null, null, null, null, null, null, null);
            core = new Core(version, mode,
                rows.FirstOrDefault(r => r.Status == "playing"),
                rows.FirstOrDefault(r => r.Status == "ready"),
                Order(rows, mode, LastServedByGuest()),
                CrewFor(ids), voters, games);
            _core = core;
            return core;
        }
    }

    public QueueSnapshot Snapshot(Guest? viewer, bool includeVideo)
    {
        var core = Current();
        QueueItemDto Dto(QueueRow r, int pos)
        {
            var g = core.Games[r.GameId];
            if (!includeVideo && g.Video is not null) g = g with { Video = null };
            var players = new List<PlayerDto> { new(1, r.GuestName, viewer is not null && r.GuestId == viewer.Id, r.GuestRemote) };
            var joined = false;
            if (core.Crews.TryGetValue(r.Id, out var crew))
                foreach (var (gid, name, remote) in crew)
                {
                    var mine = viewer is not null && gid == viewer.Id;
                    joined |= mine;
                    players.Add(new PlayerDto(players.Count + 1, name, mine, remote));
                }
            var myVote = viewer is not null && core.Voters.TryGetValue(r.Id, out var set) && set.Contains(viewer.Id);
            return new QueueItemDto(r.Id, pos, r.Status, g, r.GuestName, r.GuestRemote, r.Votes, myVote,
                viewer is not null && r.GuestId == viewer.Id, r.AddedAt, r.StartedAt,
                players, Math.Max(MaxPlayers(g.Players), players.Count), joined);
        }

        return new QueueSnapshot(
            core.Playing is null ? null : Dto(core.Playing, 0),
            core.Ready is null ? null : Dto(core.Ready, 0),
            core.Upcoming.Select((r, i) => Dto(r, i + 1)).ToList());
    }

    public QueueRow? Find(long id) => ActiveRows().FirstOrDefault(r => r.Id == id);

    public OpResult Add(Guest guest, string gameId)
    {
        var s = settings();
        var game = catalog.Get(gameId);
        if (game is null) return OpResult.Fail("not_found", "That game isn't in the library.");

        return db.Tx(() =>
        {
            var rows = ActiveRows();
            if (rows.Any(r => r.GameId == gameId))
                return OpResult.Fail("duplicate", $"{game.Title} is already in the queue.");

            if (s.RequeueCooldownMin > 0)
            {
                var lastEnded = db.Scalar("SELECT MAX(ended_at) FROM queue WHERE session_id=$s AND game_id=$g AND status='done'",
                    ("$s", session.SessionId), ("$g", gameId)) as long?;
                var until = lastEnded + s.RequeueCooldownMin * 60_000L;
                if (until > Db.Now())
                {
                    var mins = (int)Math.Ceiling((until.Value - Db.Now()) / 60_000.0);
                    return OpResult.Fail("cooldown", $"{game.Title} was just played. It can be queued again in {mins} min.");
                }
            }

            if (!guest.IsHost)
            {
                var mine = rows.Count(r => r.GuestId == guest.Id && r.Status is "queued" or "ready");
                if (mine >= s.MaxPerGuest)
                    return OpResult.Fail("limit", $"You already have {mine} game{(mine == 1 ? "" : "s")} queued (limit {s.MaxPerGuest}).");
            }

            var pos = rows.Count == 0 ? 1 : rows.Max(r => r.Pos) + 1;
            db.Exec("INSERT INTO queue(session_id,game_id,guest_id,status,pos,added_at) VALUES($s,$g,$u,'queued',$p,$t)",
                ("$s", session.SessionId), ("$g", gameId), ("$u", guest.Id), ("$p", pos), ("$t", Db.Now()));
            var id = db.Long("SELECT last_insert_rowid()");
            return OpResult.Success(new { id }, $"{game.Title} added to the queue.");
        });
    }

    public OpResult ToggleVote(Guest guest, long queueId)
    {
        return db.Tx(() =>
        {
            var row = Find(queueId);
            if (row is null || row.Status != "queued") return OpResult.Fail("not_found", "That pick isn't in the queue any more.");
            if (row.GuestId == guest.Id) return OpResult.Fail("invalid", "You can't vote for your own pick.");

            var removed = db.Exec("DELETE FROM votes WHERE queue_id=$q AND guest_id=$g", ("$q", queueId), ("$g", guest.Id));
            if (removed == 0) db.Exec("INSERT INTO votes(queue_id,guest_id) VALUES($q,$g)", ("$q", queueId), ("$g", guest.Id));
            var votes = db.Long("SELECT COUNT(*) FROM votes WHERE queue_id=$q", ("$q", queueId));
            return OpResult.Success(new { voted = removed == 0, votes });
        });
    }

    public OpResult ToggleJoin(Guest guest, long queueId)
    {
        return db.Tx(() =>
        {
            var row = Find(queueId);
            if (row is null || row.Status is not ("queued" or "ready"))
                return OpResult.Fail("not_found", "That pick isn't waiting to play any more.");
            if (row.GuestId == guest.Id) return OpResult.Fail("invalid", "It's your pick, so you're already Player 1.");

            var left = db.Exec("DELETE FROM queue_players WHERE queue_id=$q AND guest_id=$g", ("$q", queueId), ("$g", guest.Id));
            if (left > 0) return OpResult.Success(new { joined = false }, "You left that game.");

            var game = catalog.Get(row.GameId);
            var max = MaxPlayers(game?.Players);
            if (row.Crew + 1 >= max)
                return OpResult.Fail("full", max == 1 ? "That one is single player." : $"All {max} player slots are taken.");
            db.Exec("INSERT INTO queue_players(queue_id,guest_id,joined_at) VALUES($q,$g,$t)",
                ("$q", queueId), ("$g", guest.Id), ("$t", Db.Now()));
            return OpResult.Success(new { joined = true, slot = row.Crew + 2 }, $"You're Player {row.Crew + 2}.");
        });
    }

    public int RemoveGuest(string guestId) => db.Tx(() =>
    {
        var n = db.Exec("DELETE FROM queue_players WHERE guest_id=$g AND queue_id IN (SELECT id FROM queue WHERE status IN ('queued','ready'))", ("$g", guestId));
        n += db.Exec("DELETE FROM votes WHERE guest_id=$g AND queue_id IN (SELECT id FROM queue WHERE status IN ('queued','ready'))", ("$g", guestId));
        n += db.Exec("UPDATE queue SET status='skipped' WHERE guest_id=$g AND status='queued'", ("$g", guestId));
        return n;
    });

    public OpResult Remove(Guest guest, long queueId)
    {
        return db.Tx(() =>
        {
            var row = Find(queueId);
            if (row is null) return OpResult.Fail("not_found", "That pick isn't in the queue.");
            if (!guest.IsHost && (row.GuestId != guest.Id || row.Status != "queued"))
                return OpResult.Fail("forbidden", "You can only remove your own picks before they start.");
            if (row.Status == "playing") return OpResult.Fail("busy", "That game is playing. Mark it done instead.");
            db.Exec("UPDATE queue SET status='skipped', ended_at=$t WHERE id=$id", ("$t", Db.Now()), ("$id", queueId));
            return OpResult.Success();
        });
    }

    public QueueRow? PromoteNext()
    {
        return db.Tx(() =>
        {
            var rows = ActiveRows();
            if (rows.FirstOrDefault(r => r.Status == "ready") is { } existing) return existing;
            var next = Order(rows, session.Mode, LastServedByGuest()).FirstOrDefault();
            if (next is null) return null;
            db.Exec("UPDATE queue SET status='ready' WHERE id=$id", ("$id", next.Id));
            return next with { Status = "ready" };
        });
    }

    public OpResult MarkPlaying(long? queueId)
    {
        return db.Tx(() =>
        {
            var rows = ActiveRows();
            var target = queueId is null ? rows.FirstOrDefault(r => r.Status == "ready") : rows.FirstOrDefault(r => r.Id == queueId);
            if (target is null) return OpResult.Fail("not_found", "Nothing is ready to play. Call the next game first.");
            var now = Db.Now();
            foreach (var p in rows.Where(r => r.Status == "playing" && r.Id != target.Id))
                db.Exec("UPDATE queue SET status='done', ended_at=$t WHERE id=$id", ("$t", now), ("$id", p.Id));
            foreach (var p in rows.Where(r => r.Status == "ready" && r.Id != target.Id))
                db.Exec("UPDATE queue SET status='queued' WHERE id=$id", ("$id", p.Id));
            db.Exec("UPDATE queue SET status='playing', started_at=$t WHERE id=$id", ("$t", now), ("$id", target.Id));
            return OpResult.Success(new { id = target.Id, gameId = target.GameId });
        });
    }

    public QueueRow? MarkDone()
    {
        return db.Tx(() =>
        {
            var playing = ActiveRows().FirstOrDefault(r => r.Status == "playing");
            if (playing is null) return null;
            db.Exec("UPDATE queue SET status='done', ended_at=$t WHERE id=$id", ("$t", Db.Now()), ("$id", playing.Id));
            return playing;
        });
    }

    public OpResult Skip(long queueId)
    {
        var n = db.Exec("UPDATE queue SET status='skipped', ended_at=$t WHERE id=$id AND status IN ('queued','ready','playing')",
            ("$t", Db.Now()), ("$id", queueId));
        return n > 0 ? OpResult.Success() : OpResult.Fail("not_found", "That pick isn't in the queue.");
    }

    public OpResult Move(long queueId, int toIndex)
    {
        if (session.Mode != QueueMode.HostLock)
            return OpResult.Fail("invalid", "Switch to Host Lock mode to reorder the queue by hand.");
        return db.Tx(() =>
        {
            var order = OrderedUpcoming();
            var item = order.FirstOrDefault(r => r.Id == queueId);
            if (item is null) return OpResult.Fail("not_found", "That pick isn't upcoming.");
            order.Remove(item);
            order.Insert(Math.Clamp(toIndex, 0, order.Count), item);
            WritePositions(order);
            return OpResult.Success();
        });
    }

    public void FreezeOrder(QueueMode fromMode)
    {
        db.Tx(() =>
        {
            var rows = ActiveRows();
            WritePositions(Order(rows, fromMode, LastServedByGuest()));
        });
    }

    void WritePositions(List<QueueRow> order)
    {
        for (var i = 0; i < order.Count; i++)
            db.Exec("UPDATE queue SET pos=$p WHERE id=$id", ("$p", (double)(i + 1)), ("$id", order[i].Id));
    }

    public int Clear() =>
        db.Exec("UPDATE queue SET status='skipped', ended_at=$t WHERE session_id=$s AND status IN ('queued','ready')",
            ("$t", Db.Now()), ("$s", session.SessionId));
}
