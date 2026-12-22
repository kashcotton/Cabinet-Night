using System.Net;
using System.Text.Json;
using CabinetNight.Config;
using CabinetNight.Indexer;
using CabinetNight.Plugin;
using CabinetNight.Popup;
using CabinetNight.Server;

namespace CabinetNight.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.4.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.100.1.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fd12::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:192.168.1.9", true)]
    [InlineData("::ffff:1.1.1.1", false)]
    public void Private_address_check(string ip, bool expected) =>
        Assert.Equal(expected, NetUtil.IsPrivateOrLoopback(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("192.168.1.20:8787", true)]
    [InlineData("localhost:8787", true)]
    [InlineData("[::1]:8787", true)]
    [InlineData("evil.example.com", false)]
    [InlineData("rebind.attacker.net:8787", false)]
    [InlineData(null, false)]
    public void Host_header_allowlist_blocks_dns_rebinding(string? host, bool expected) =>
        Assert.Equal(expected, CabinetApp.IsHostHeaderAllowed(host));

    [Fact]
    public void Fail_tracker_locks_after_threshold_and_expires()
    {
        var now = DateTimeOffset.UnixEpoch;
        var t = new FailTracker(3, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), () => now);
        Assert.False(t.Fail("ip"));
        Assert.False(t.Fail("ip"));
        Assert.True(t.Fail("ip"));
        Assert.True(t.IsLocked("ip", out var left));
        Assert.Equal(TimeSpan.FromMinutes(10), left);
        Assert.False(t.IsLocked("other", out _));
        now += TimeSpan.FromMinutes(11);
        Assert.False(t.IsLocked("ip", out _));
    }

    [Fact]
    public void Repeat_offenders_get_longer_lockouts_up_to_a_cap()
    {
        var now = DateTimeOffset.UnixEpoch;
        var t = new FailTracker(2, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), () => now, maxLock: TimeSpan.FromMinutes(30));
        TimeSpan Lock()
        {
            t.Fail("ip"); t.Fail("ip");
            Assert.True(t.IsLocked("ip", out var left));
            now += left + TimeSpan.FromSeconds(1);
            return left;
        }
        Assert.Equal(TimeSpan.FromMinutes(10), Lock());
        Assert.Equal(TimeSpan.FromMinutes(20), Lock());
        Assert.Equal(TimeSpan.FromMinutes(30), Lock());
        Assert.Equal(TimeSpan.FromMinutes(30), Lock());
    }

    [Fact]
    public void Trackers_stay_bounded_when_flooded_from_many_addresses()
    {
        var now = DateTimeOffset.UnixEpoch;
        var t = new FailTracker(5, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), () => now);
        var r = new RateLimiter(() => now);
        for (var i = 0; i < 50_000; i++)
        {
            t.Fail("ip" + i);
            r.TryTake("join", "ip" + i);
            if (i % 1000 == 0) now += TimeSpan.FromMinutes(1);
        }
        Assert.True(t.Count <= 4096);
        Assert.True(r.Count <= 20_000);
    }

    [Fact]
    public void Codes_compare_ignoring_case_spaces_and_dashes()
    {
        Assert.True(Secrets.FixedTimeEquals("abcde-23456", "ABCDE23456"));
        Assert.True(Secrets.FixedTimeEquals(" ABCDE 23456 ", "ABCDE23456"));
        Assert.False(Secrets.FixedTimeEquals("ABCDE2345", "ABCDE23456"));
        Assert.False(Secrets.FixedTimeEquals("", "ABCDE23456"));
    }

    [Fact]
    public void Fail_tracker_window_forgets_old_failures()
    {
        var now = DateTimeOffset.UnixEpoch;
        var t = new FailTracker(2, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), () => now);
        t.Fail("ip");
        now += TimeSpan.FromMinutes(2);
        Assert.False(t.Fail("ip"));
    }

    [Fact]
    public void Rate_limiter_allows_burst_then_refills()
    {
        var now = DateTimeOffset.UnixEpoch;
        var r = new RateLimiter(() => now);
        for (var i = 0; i < 3; i++) Assert.True(r.TryTake("queue_add", "g"));
        Assert.False(r.TryTake("queue_add", "g"));
        Assert.True(r.TryTake("queue_add", "other"));
        now += TimeSpan.FromSeconds(15);
        Assert.True(r.TryTake("queue_add", "g"));
    }

    [Fact]
    public void Secrets_pins_compare_case_insensitively_and_constant_time()
    {
        Assert.True(Secrets.FixedTimeEquals(" abcd2345 ", "ABCD2345"));
        Assert.False(Secrets.FixedTimeEquals("1234", "12345"));
    }

    [Fact]
    public void Duplicate_guest_names_get_a_number()
    {
        using var db = new CabinetNight.Data.Db(":memory:");
        var guests = new GuestService(db);
        Assert.Equal("Priya", guests.Create("Priya", false).Guest.Name);
        Assert.Equal("priya 2", guests.Create("priya", false).Guest.Name);
        Assert.Equal("Priya 3", guests.Create("Priya", false).Guest.Name);
        var sam = guests.Create("Sam", false).Guest;
        Assert.Equal("Sam", guests.Rename(sam, "Sam")!.Name);
        Assert.Equal("Priya 4", guests.Rename(sam, "Priya")!.Name);
    }

    [Fact]
    public void Guest_names_are_sanitized()
    {
        Assert.Equal("Sam", GuestService.CleanName("  Sam  "));
        Assert.Equal("scriptalert(1)/s", GuestService.CleanName("<script>alert(1)</script>"));
        Assert.Null(GuestService.CleanName("   "));
        Assert.Equal(16, GuestService.CleanName(new string('x', 40))!.Length);
    }
}

public class ConfigTests
{
    [Fact]
    public void Env_args_and_hyperhq_json_map_to_settings()
    {
        var env = AppSettings.FromEnvironment(new System.Collections.Hashtable { ["CN_DATABASES_DIR"] = "/hs/Databases", ["CN_MAX_PER_GUEST"] = "4", ["PATH"] = "x" });
        var args = AppSettings.FromArgs(["--remote-access", "--lan-port=9000", "--default-mode", "round_robin"]);
        var json = AppSettings.FromJson(JsonDocument.Parse("""{"cabinetQrCorner":"top_left","autoAdvance":false,"requeueCooldownMin":10}""").RootElement);
        var s = AppSettings.From(json, AppSettings.From(args, AppSettings.From(env)));
        Assert.Equal("/hs/Databases", s.DatabasesDir);
        Assert.Equal(4, s.MaxPerGuest);
        Assert.True(s.RemoteAccess);
        Assert.Equal(9000, s.LanPort);
        Assert.Equal(QueueMode.RoundRobin, s.DefaultMode);
        Assert.Equal(PopupCorner.TopLeft, s.CabinetQrCorner);
        Assert.False(s.AutoAdvance);
        Assert.Equal(10, s.RequeueCooldownMin);
        Assert.Equal(9001, s.EffectiveRemotePort);
    }

    [Fact]
    public void Out_of_range_values_are_clamped_and_junk_ignored()
    {
        var s = AppSettings.From(new Dictionary<string, string?> { ["maxPerGuest"] = "999", ["defaultMode"] = "chaos", ["lanPort"] = "80" });
        Assert.Equal(20, s.MaxPerGuest);
        Assert.Equal(QueueMode.Democracy, s.DefaultMode);
        Assert.Equal(1024, s.LanPort);
    }

    static JsonElement Manifest()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "plugin", "plugin.json"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!, "plugin", "plugin.json"))).RootElement;
    }

    [Fact]
    public void Library_is_found_from_the_plugin_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "cn-loc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var hs = Path.Combine(root, "HyperSpin");
            Directory.CreateDirectory(Path.Combine(hs, "Databases", "Main Menu"));
            File.WriteAllText(Path.Combine(hs, "Databases", "Main Menu", "Main Menu.xml"), "<menu><game name=\"Arcade\"/></menu>");
            Directory.CreateDirectory(Path.Combine(hs, "Databases", "Arcade"));
            File.WriteAllText(Path.Combine(hs, "Databases", "Arcade", "Arcade.xml"), "<menu></menu>");
            var plugin = Directory.CreateDirectory(Path.Combine(hs, "plugins", "cabinet-night")).FullName;
            var empty = Directory.CreateDirectory(Path.Combine(root, "Other", "Databases")).Parent!.FullName;

            Assert.Equal(Path.Combine(hs, "Databases"), Indexer.LibraryLocator.FindDatabases(plugin));
            Assert.Equal(Path.Combine(hs, "Databases"), Indexer.LibraryLocator.FindDatabases(Path.Combine(root, "nowhere"), [empty, hs]));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Setup_choices_stick_until_the_plugin_setting_changes()
    {
        var dir = Directory.CreateTempSubdirectory("cn-setup-");
        try
        {
            var plugin = new AppSettings { DataDir = dir.FullName };
            var store = SetupStore.Load(dir.FullName);
            Assert.False(store.Done);
            store.Save(plugin, new Dictionary<string, string?> { ["databasesDir"] = "/hs/Databases", ["tvBoard"] = "true", ["roomPin"] = "1111" }, done: true);

            var again = SetupStore.Load(dir.FullName);
            Assert.True(again.Done);
            var applied = again.Apply(plugin);
            Assert.Equal("/hs/Databases", applied.DatabasesDir);
            Assert.True(applied.TvBoard);
            Assert.Equal(plugin.RoomPin, applied.RoomPin);

            var changed = again.Apply(plugin with { DatabasesDir = "/other/Databases", TvBoard = true });
            Assert.Equal("/other/Databases", changed.DatabasesDir);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Library_inspection_accepts_root_or_databases_and_browsing_lists_only_folders()
    {
        var root = Directory.CreateTempSubdirectory("cn-insp-").FullName;
        try
        {
            var fx = MockFixtures.Ensure(Path.Combine(root, "HyperSpin"));
            var hs = Directory.GetParent(fx.DatabasesDir)!.FullName;
            File.WriteAllText(Path.Combine(hs, "secret.txt"), "x");
            Assert.Equal(fx.DatabasesDir, Indexer.LibraryLocator.Inspect(hs)!.DatabasesDir);
            Assert.Equal(hs, Indexer.LibraryLocator.Inspect(fx.DatabasesDir)!.Root);
            Assert.Null(Indexer.LibraryLocator.Inspect(root));
            Assert.Null(Indexer.LibraryLocator.Inspect("relative/path"));
            var b = Indexer.LibraryLocator.Browse(hs);
            Assert.NotNull(b.Library);
            Assert.DoesNotContain(b.Dirs, d => d.Name == "secret.txt");
            Assert.Contains(b.Dirs, d => d.Name == "Databases");
            Assert.Null(Indexer.LibraryLocator.Browse("../../etc").Path);

            var cov = Indexer.ArtworkCheck.Run(fx.DatabasesDir, fx.MediaRoot, [], TimeSpan.FromSeconds(10));
            Assert.Equal(28, cov.Games);
            Assert.True(cov.Art > 10);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Media_folders_from_hyperhq_are_found_in_any_shape()
    {
        var root = Directory.CreateTempSubdirectory("cn-hqm-").FullName;
        try
        {
            var media = Directory.CreateDirectory(Path.Combine(root, "Media")).FullName;
            var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
            {
                folders = new object[] { new { path = media }, "not a path", new { nested = new[] { root, Path.Combine(root, "missing") } } },
            })).RootElement;
            var found = Indexer.MediaScan.DirectoriesIn(json);
            Assert.Equal([media, Path.TrimEndingDirectorySeparator(root)], found.Select(Path.TrimEndingDirectorySeparator));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Tv_board_is_off_unless_asked_for()
    {
        Assert.False(new AppSettings().TvBoard);
        Assert.True(AppSettings.From(new Dictionary<string, string?> { ["tvBoard"] = "true" }).TvBoard);
    }

    [Fact]
    public void Plugin_manifest_has_required_fields()
    {
        var m = Manifest();
        foreach (var f in new[] { "id", "name", "version", "description", "author", "type", "capabilities", "permissions" })
            Assert.True(m.TryGetProperty(f, out _), $"plugin.json missing {f}");
        Assert.Equal("executable", m.GetProperty("type").GetString());
        Assert.Matches("^[a-z0-9_-]{1,128}$", m.GetProperty("id").GetString());
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", m.GetProperty("version").GetString());
        Assert.Matches("^https://github\\.com/[^/]+/[^/]+$", m.GetProperty("repository").GetString());
        Assert.Contains(m.GetProperty("pluginHosts").EnumerateArray(), h => h.GetString() == "hyperhq");
        Assert.NotEmpty(m.GetProperty("capabilities").EnumerateArray());
        Assert.Contains(m.GetProperty("capabilities").EnumerateArray(), c => c.GetProperty("name").GetString() == "persistent-service");
        foreach (var p in m.GetProperty("permissions").EnumerateArray())
        {
            Assert.Contains(p.GetProperty("type").GetString(), new[] { "file", "network", "system", "database", "process", "credential" });
            Assert.False(string.IsNullOrWhiteSpace(p.GetProperty("scope").GetString()));
        }
    }

    [Fact]
    public void Every_manifest_setting_key_is_understood_by_the_app()
    {
        var known = typeof(AppSettings).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Manifest().GetProperty("settings").EnumerateArray())
        {
            var key = s.GetProperty("key").GetString()!;
            Assert.Contains(key, known);
            Assert.True(s.TryGetProperty("label", out _), $"{key} needs a label");
            if (s.TryGetProperty("options", out var opts))
                foreach (var o in opts.EnumerateArray())
                {
                    var v = o.GetProperty("value").GetString()!;
                    var parsed = AppSettings.From(new Dictionary<string, string?> { [key] = v });
                    var prop = typeof(AppSettings).GetProperties().First(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(v.Replace("_", ""), prop.GetValue(parsed)!.ToString()!.ToLowerInvariant());
                }
        }
    }

    [Fact]
    public void Manifest_actions_match_plugin_host()
    {
        var ids = Manifest().GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()!).ToHashSet();
        Assert.Equal(ids, PluginHost.Actions.Select(a => a.Id).ToHashSet());
    }
}

public class PluginProtocolTests
{
    [Fact]
    public async Task Test_is_false_before_initialize_and_unknown_methods_return_error_envelopes()
    {
        var host = new PluginHost(null, () => new AppSettings());
        Assert.Equal(false, await host.HandleAsync("test", default));

        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var id = JsonDocument.Parse("\"msg_1\"").RootElement;
        var resp = JsonSerializer.SerializeToElement(await Protocol.DispatchAsync(host, id, "bogus", default, log), Protocol.Json);
        Assert.Equal("msg_1", resp.GetProperty("id").GetString());
        Assert.Equal("error", resp.GetProperty("type").GetString());
        Assert.True(resp.GetProperty("error").GetProperty("recoverable").GetBoolean());

        var ok = JsonSerializer.SerializeToElement(await Protocol.DispatchAsync(host, id, "test", default, log), Protocol.Json);
        Assert.Equal("response", ok.GetProperty("type").GetString());
        Assert.False(ok.GetProperty("data").GetBoolean());
    }
}

public class IndexerTests
{
    [Fact]
    public void Parses_games_skips_disabled_and_repairs_bare_ampersands()
    {
        var dir = Directory.CreateTempSubdirectory("cn-xml-");
        try
        {
            var xml = Path.Combine(dir.FullName, "Arcade.xml");
            File.WriteAllText(xml, """
                <?xml version="1.0"?>
                <menu>
                  <game name="pacfox"><description>Pac Fox</description><year>1981</year><manufacturer>Acme</manufacturer><enabled>Yes</enabled></game>
                  <game name="cats&dogs"><description>Cats & Dogs</description></game>
                  <game name="off"><description>Hidden</description><enabled>No</enabled></game>
                  <game name=""><description>No name</description></game>
                </menu>
                """);
            var games = HyperSpinXml.ReadGames(xml);
            Assert.Equal(["pacfox", "cats&dogs"], games.Select(g => g.Name));
            Assert.Equal("Cats & Dogs", games[1].Title);
            Assert.Equal("1981", games[0].Year);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void External_entities_are_not_resolved()
    {
        var doc = HyperSpinXml.TryParse("""<?xml version="1.0"?><!DOCTYPE menu [<!ENTITY x SYSTEM "file:///etc/passwd">]><menu><game name="a"><description>&x;</description></game></menu>""");
        var text = doc is null ? "" : string.Concat(doc.Descendants("description").Select(d => d.Value));
        Assert.DoesNotContain("root:", text);
    }

    [Fact]
    public async Task Mock_fixtures_index_end_to_end_without_touching_sources()
    {
        var dir = Directory.CreateTempSubdirectory("cn-fx-");
        try
        {
            var fx = MockFixtures.Ensure(Path.Combine(dir.FullName, "hs"));
            var before = Directory.EnumerateFiles(fx.MediaRoot, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f));
            using var db = new CabinetNight.Data.Db(":memory:");
            var s = new AppSettings { DatabasesDir = fx.DatabasesDir, MediaRoot = fx.MediaRoot, DataDir = Path.Combine(dir.FullName, "data"), VideoPreviews = false };
            var idx = new IndexerService(db, () => s, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            await idx.RunAsync(CancellationToken.None);

            Assert.Equal(28, idx.Status.Games);
            Assert.Equal(3, db.Long("SELECT COUNT(*) FROM systems"));
            Assert.True(db.Long("SELECT COUNT(*) FROM games WHERE art IS NOT NULL") > 10);
            Assert.True(db.Long("SELECT COUNT(*) FROM games WHERE art IS NULL AND wheel IS NULL") >= 1);
            foreach (var (f, t) in before) Assert.Equal(t, File.GetLastWriteTimeUtc(f));
            Assert.NotEmpty(Directory.EnumerateFiles(idx.CacheDir, "*.webp", SearchOption.AllDirectories));

            await idx.RunAsync(CancellationToken.None);
            Assert.Equal(28, db.Long("SELECT COUNT(*) FROM games"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Popup_card_renders_at_requested_height()
    {
        using var bmp = PopupCard.Render("http://192.168.1.2:8787/#pin=1234", "1234", null, 500);
        Assert.Equal(500, bmp.Height);
        Assert.Equal(360, bmp.Width);
        Assert.Equal(SkiaSharp.SKColorType.Bgra8888, bmp.ColorType);
    }
}
