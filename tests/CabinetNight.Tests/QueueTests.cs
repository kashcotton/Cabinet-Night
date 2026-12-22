using CabinetNight.Config;
using CabinetNight.Data;
using CabinetNight.Domain;
using CabinetNight.Server;

namespace CabinetNight.Tests;

public sealed class QueueTests : IDisposable
{
    readonly Db _db = new(":memory:");
    AppSettings _settings = new() { MaxPerGuest = 2, RequeueCooldownMin = 30 };
    readonly Catalog _catalog;
    readonly SessionService _session;
    readonly QueueService _queue;
    readonly GuestService _guests;

    public QueueTests()
    {
        _catalog = new Catalog(_db);
        _session = new SessionService(_db, () => _settings);
        _queue = new QueueService(_db, _catalog, _session, () => _settings);
        _guests = new GuestService(_db);
        _db.Exec("INSERT INTO systems(name,game_count,seen_at) VALUES('Arcade',10,0)");
        for (var i = 0; i < 10; i++)
            _db.Exec("INSERT INTO games(id,system,name,title,search,seen_at) VALUES($id,'Arcade',$n,$t,$s,0)",
                ("$id", $"g{i:000000000000000}"), ("$n", $"rom{i}"), ("$t", $"Game {i}"), ("$s", $"game {i}"));
    }

    static string G(int i) => $"g{i:000000000000000}";
    Guest NewGuest(string name) => _guests.Create(name, remote: false).Guest;

    [Fact]
    public void Add_rejects_duplicates_and_enforces_per_guest_limit()
    {
        var sam = NewGuest("Sam");
        var alex = NewGuest("Alex");
        Assert.True(_queue.Add(sam, G(1)).Ok);
        Assert.Equal("duplicate", _queue.Add(alex, G(1)).Error);
        Assert.True(_queue.Add(sam, G(2)).Ok);
        Assert.Equal("limit", _queue.Add(sam, G(3)).Error);
        Assert.Equal("not_found", _queue.Add(sam, "nope").Error);
    }

    [Fact]
    public void Host_is_exempt_from_the_limit()
    {
        var host = NewGuest("Host");
        _guests.PromoteHost(host);
        host = host with { IsHost = true };
        for (var i = 0; i < 5; i++) Assert.True(_queue.Add(host, G(i)).Ok);
    }

    [Fact]
    public void Cooldown_blocks_requeue_after_a_game_finishes()
    {
        var sam = NewGuest("Sam");
        _queue.Add(sam, G(1));
        _queue.PromoteNext();
        _queue.MarkPlaying(null);
        _queue.MarkDone();
        Assert.Equal("cooldown", _queue.Add(sam, G(1)).Error);

        _settings = _settings with { RequeueCooldownMin = 0 };
        Assert.True(_queue.Add(sam, G(1)).Ok);
    }

    [Fact]
    public void Votes_toggle_and_self_votes_are_refused()
    {
        var sam = NewGuest("Sam");
        var alex = NewGuest("Alex");
        _queue.Add(sam, G(1));
        var id = _queue.OrderedUpcoming()[0].Id;

        Assert.Equal("invalid", _queue.ToggleVote(sam, id).Error);
        Assert.True(_queue.ToggleVote(alex, id).Ok);
        Assert.Equal(1, _queue.OrderedUpcoming()[0].Votes);
        Assert.True(_queue.ToggleVote(alex, id).Ok);
        Assert.Equal(0, _queue.OrderedUpcoming()[0].Votes);
    }

    [Fact]
    public void Democracy_orders_by_votes_then_age()
    {
        var a = NewGuest("A"); var b = NewGuest("B"); var c = NewGuest("C");
        _queue.Add(a, G(1));
        _queue.Add(b, G(2));
        _queue.Add(c, G(3));
        var third = _queue.OrderedUpcoming().Single(r => r.GameId == G(3)).Id;
        _queue.ToggleVote(a, third);
        Assert.Equal([G(3), G(1), G(2)], _queue.OrderedUpcoming().Select(r => r.GameId));
    }

    [Fact]
    public void Round_robin_interleaves_guests()
    {
        var rows = new List<QueueRow>
        {
            Row(1, "a", 100), Row(2, "a", 101), Row(3, "a", 102),
            Row(4, "b", 200), Row(5, "c", 300), Row(6, "b", 301),
        };
        var order = QueueService.Order(rows, QueueMode.RoundRobin, new Dictionary<string, long>()).Select(r => r.Id);
        Assert.Equal([1L, 4, 5, 2, 6, 3], order);
    }

    [Fact]
    public void Round_robin_puts_least_recently_served_guest_first()
    {
        var rows = new List<QueueRow> { Row(1, "a", 100), Row(2, "b", 200) };
        var served = new Dictionary<string, long> { ["a"] = 5000 };
        Assert.Equal([2L, 1], QueueService.Order(rows, QueueMode.RoundRobin, served).Select(r => r.Id));
    }

    [Fact]
    public void Host_lock_uses_manual_positions_and_move_reorders()
    {
        var a = NewGuest("A");
        _guests.PromoteHost(a);
        a = a with { IsHost = true };
        _queue.Add(a, G(1)); _queue.Add(a, G(2)); _queue.Add(a, G(3));

        Assert.Equal("invalid", _queue.Move(_queue.OrderedUpcoming()[2].Id, 0).Error);

        _session.Mode = QueueMode.HostLock;
        var last = _queue.OrderedUpcoming()[2].Id;
        Assert.True(_queue.Move(last, 0).Ok);
        Assert.Equal([G(3), G(1), G(2)], _queue.OrderedUpcoming().Select(r => r.GameId));
    }

    [Fact]
    public void Freeze_order_preserves_democracy_order_when_switching_to_host_lock()
    {
        var a = NewGuest("A"); var b = NewGuest("B");
        _queue.Add(a, G(1)); _queue.Add(b, G(2));
        _queue.ToggleVote(a, _queue.OrderedUpcoming().Single(r => r.GameId == G(2)).Id);
        _queue.FreezeOrder(QueueMode.Democracy);
        _session.Mode = QueueMode.HostLock;
        _queue.ToggleVote(a, _queue.OrderedUpcoming().Single(r => r.GameId == G(2)).Id);
        Assert.Equal([G(2), G(1)], _queue.OrderedUpcoming().Select(r => r.GameId));
    }

    [Fact]
    public void Lifecycle_ready_playing_done()
    {
        var a = NewGuest("A");
        _queue.Add(a, G(1)); _queue.Add(NewGuest("B"), G(2));
        var ready = _queue.PromoteNext();
        Assert.Equal(G(1), ready!.GameId);
        Assert.Equal(ready.Id, _queue.PromoteNext()!.Id);
        Assert.True(_queue.MarkPlaying(null).Ok);
        var snap = _queue.Snapshot(a, includeVideo: true);
        Assert.Equal(G(1), snap.NowPlaying!.Game.Id);
        Assert.Null(snap.Ready);
        Assert.Single(snap.Upcoming);
        Assert.Equal(G(1), _queue.MarkDone()!.GameId);
        Assert.Null(_queue.Snapshot(a, true).NowPlaying);
    }

    [Fact]
    public void Guests_can_only_remove_their_own_queued_picks()
    {
        var a = NewGuest("A"); var b = NewGuest("B");
        _queue.Add(a, G(1));
        var id = _queue.OrderedUpcoming()[0].Id;
        Assert.Equal("forbidden", _queue.Remove(b, id).Error);
        Assert.True(_queue.Remove(a, id).Ok);
        Assert.Empty(_queue.OrderedUpcoming());
    }

    [Fact]
    public void Scores_validate_initials_and_rank()
    {
        var scores = new ScoreService(_db, _catalog, _session);
        var a = NewGuest("A");
        Assert.Equal("invalid", scores.Submit(a, G(1), "AB", 10).Error);
        Assert.Equal("invalid", scores.Submit(a, G(1), "A1C", 10).Error);
        Assert.Equal("invalid", scores.Submit(a, G(1), "ABC", -1).Error);
        Assert.True(scores.Submit(a, G(1), "abc", 100).Ok);
        Assert.True(scores.Submit(a, G(1), "XYZ", 500).Ok);
        var top = scores.TopForGame(G(1), a);
        Assert.Equal(["XYZ", "ABC"], top.Select(s => s.Initials));
        Assert.All(top, s => Assert.True(s.Mine));
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("1-4", 4)]
    [InlineData("2P alt", 2)]
    [InlineData("4 Simultaneous", 4)]
    [InlineData("unknown", 2)]
    public void Player_count_is_read_from_the_database_text(string? players, int expected) =>
        Assert.Equal(expected, QueueService.MaxPlayers(players));

    [Fact]
    public void Guests_join_player_slots_until_the_game_is_full()
    {
        _db.Exec("UPDATE games SET players='3' WHERE id=$id", ("$id", G(1)));
        var sam = NewGuest("Sam"); var jo = NewGuest("Jo"); var max = NewGuest("Max"); var lee = NewGuest("Lee");
        _queue.Add(sam, G(1));
        var id = _queue.OrderedUpcoming()[0].Id;

        Assert.Equal("invalid", _queue.ToggleJoin(sam, id).Error);
        Assert.True(_queue.ToggleJoin(jo, id).Ok);
        Assert.True(_queue.ToggleJoin(max, id).Ok);
        Assert.Equal("full", _queue.ToggleJoin(lee, id).Error);

        var item = _queue.Snapshot(jo, includeVideo: false).Upcoming[0];
        Assert.Equal(["Sam", "Jo", "Max"], item.Players.Select(p => p.Name));
        Assert.Equal([1, 2, 3], item.Players.Select(p => p.Slot));
        Assert.True(item.Joined);
        Assert.Equal(3, item.MaxPlayers);

        Assert.True(_queue.ToggleJoin(jo, id).Ok);
        Assert.True(_queue.ToggleJoin(lee, id).Ok);
        Assert.Equal(["Sam", "Max", "Lee"], _queue.PlayerNames(_queue.Find(id)!));
    }

    [Fact]
    public void Online_guests_take_player_slots_and_single_player_games_have_none()
    {
        _db.Exec("UPDATE games SET players='1' WHERE id=$id", ("$id", G(2)));
        var sam = NewGuest("Sam");
        var online = _guests.Create("Remy", remote: true).Guest;
        _queue.Add(sam, G(1));
        _queue.Add(sam, G(2));
        var two = _queue.OrderedUpcoming().Single(r => r.GameId == G(1)).Id;
        var solo = _queue.OrderedUpcoming().Single(r => r.GameId == G(2)).Id;
        Assert.True(_queue.ToggleJoin(online, two).Ok);
        var slot = _queue.Snapshot(sam, false).Upcoming.Single(i => i.Id == two).Players[1];
        Assert.True(slot.Remote);
        Assert.Equal("Remy", slot.Name);
        Assert.Equal("full", _queue.ToggleJoin(NewGuest("Jo"), solo).Error);
    }

    [Fact]
    public void Removing_a_guest_clears_their_picks_votes_and_slots()
    {
        var sam = NewGuest("Sam");
        var remy = _guests.Create("Remy", remote: true).Guest;
        _queue.Add(sam, G(1));
        _queue.Add(remy, G(2));
        var samPick = _queue.OrderedUpcoming().Single(r => r.GameId == G(1)).Id;
        _queue.ToggleJoin(remy, samPick);
        _queue.ToggleVote(remy, samPick);
        Assert.True(_guests.Revoke(remy.Id));
        _queue.RemoveGuest(remy.Id);
        var left = _queue.Snapshot(sam, false).Upcoming;
        Assert.Equal([G(1)], left.Select(i => i.Game.Id));
        Assert.Single(left[0].Players);
        Assert.Equal(0, left[0].Votes);
        Assert.False(_guests.Revoke(remy.Id));
    }

    [Fact]
    public void Joined_players_lift_a_pick_in_democracy()
    {
        var a = NewGuest("A"); var b = NewGuest("B");
        _queue.Add(a, G(1));
        _queue.Add(b, G(2));
        _queue.ToggleJoin(a, _queue.OrderedUpcoming().Single(r => r.GameId == G(2)).Id);
        Assert.Equal([G(2), G(1)], _queue.OrderedUpcoming().Select(r => r.GameId));
    }

    [Fact]
    public void Snapshot_cache_never_serves_stale_state()
    {
        var a = NewGuest("A"); var b = NewGuest("B");
        _queue.Add(a, G(1));
        _queue.Add(b, G(2));
        Assert.Equal([G(1), G(2)], _queue.Snapshot(a, false).Upcoming.Select(i => i.Game.Id));

        var second = _queue.Snapshot(a, false).Upcoming[1];
        _queue.ToggleVote(a, second.Id);
        var after = _queue.Snapshot(a, false);
        Assert.Equal([G(2), G(1)], after.Upcoming.Select(i => i.Game.Id));
        Assert.True(after.Upcoming[0].MyVote);
        Assert.False(_queue.Snapshot(b, false).Upcoming[0].MyVote);

        _queue.ToggleJoin(a, second.Id);
        Assert.True(_queue.Snapshot(a, false).Upcoming[0].Joined);
        Assert.Equal(["B", "A"], _queue.Snapshot(b, false).Upcoming[0].Players.Select(p => p.Name));

        _guests.Rename(a, "Ace");
        Assert.Equal("Ace", _queue.Snapshot(b, false).Upcoming[1].AddedBy);

        _queue.FreezeOrder(QueueMode.Democracy);
        _session.Mode = QueueMode.HostLock;
        _queue.Move(_queue.OrderedUpcoming()[1].Id, 0);
        Assert.Equal([G(1), G(2)], _queue.Snapshot(a, false).Upcoming.Select(i => i.Game.Id));
    }

    static QueueRow Row(long id, string guest, long added, int votes = 0) =>
        new(id, $"game{id}", guest, guest, false, "queued", id, added, null, votes);

    public void Dispose() => _db.Dispose();
}
