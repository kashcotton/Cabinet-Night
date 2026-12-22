using CabinetNight;
using CabinetNight.Config;
using CabinetNight.Infra;
using CabinetNight.Plugin;

if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        Cabinet Night - arcade party companion (unofficial community plugin for HyperSpin)

        Usage:
          CabinetNight --standalone [--mock] [--databases-dir DIR] [--media-root DIR] [--lan-port 8787] [--remote-access]
          CabinetNight --index-only --databases-dir DIR [--media-root DIR]
          CabinetNight --show-popup [--seconds 10] [--cabinet-qr-corner bottom_right]
          CabinetNight --render-popup card.png [--height 1080] [--card join|up_next]

        Every setting can also come from CN_* environment variables (CN_DATABASES_DIR, CN_ROOM_PIN, ...).
        Inside HyperHQ the plugin settings screen supplies them. See README.md.
        """);
    return 0;
}

var cli = AppSettings.FromArgs(args);
var env = AppSettings.FromEnvironment(Environment.GetEnvironmentVariables());
var pluginSettingsJson = Environment.GetEnvironmentVariable("PLUGIN_SETTINGS");
var fromPluginEnv = new Dictionary<string, string?>();
if (!string.IsNullOrWhiteSpace(pluginSettingsJson))
{
    try { fromPluginEnv = AppSettings.FromJson(System.Text.Json.JsonDocument.Parse(pluginSettingsJson).RootElement); } catch { }
}
var baseline = AppSettings.From(cli, AppSettings.From(env, AppSettings.From(fromPluginEnv)));
Log.Configure(baseline.DataDir);
var log = Log.For("Program");

using var cts = new CancellationTokenSource();
void OnSignal(System.Runtime.InteropServices.PosixSignalContext c) { c.Cancel = true; try { cts.Cancel(); } catch (ObjectDisposedException) { } }
using var sigInt = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, OnSignal);
using var sigTerm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, OnSignal);
AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { cts.Cancel(); } catch (ObjectDisposedException) { } };

var standalone = args.Contains("--standalone") || args.Contains("--mock");

var renderIdx = Array.IndexOf(args, "--render-popup");
if (renderIdx >= 0)
{
    var outPath = renderIdx + 1 < args.Length && !args[renderIdx + 1].StartsWith("--") ? args[renderIdx + 1] : "popup-preview.png";
    var h = cli.TryGetValue("height", out var hs) && int.TryParse(hs, out var hv) ? hv : 1080;
    var upNext = cli.TryGetValue("card", out var kind) && kind?.Replace("-", "_") == "up_next";
    using var card = upNext
        ? CabinetNight.Popup.PopupCard.RenderUpNext("Robo Rodeo Championship Edition", "Arcade", ["Sam", "Alexandria", "Jo"], (int)(h * 0.46))
        : CabinetNight.Popup.PopupCard.Render("http://192.168.1.20:8787/#pin=4821", "4821", null, (int)(h * 0.46));
    using var png = card.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
    await File.WriteAllBytesAsync(outPath, png.ToArray());
    Console.WriteLine($"Wrote {outPath} ({card.Width}x{card.Height}) as it would appear on a {h}p cabinet screen.");
    return 0;
}

if (args.Contains("--show-popup"))
{
    var seconds = cli.TryGetValue("seconds", out var ss) && int.TryParse(ss, out var sv) ? Math.Clamp(sv, 3, 120) : 10;
    var settings = baseline with { CabinetQrPopup = true, CabinetQrSeconds = seconds };
    using var popup = new CabinetNight.Popup.CabinetPopup(() => settings, () => false,
        () => ("http://192.168.1.20:8787/#pin=4821", "4821"), Log.Factory.CreateLogger("popup"));
    var problem = popup.Show(force: true);
    if (problem is not null) { Console.Error.WriteLine(problem); return 1; }
    Console.WriteLine($"Showing the cabinet popup for {seconds} s ({settings.CabinetQrCorner}).");
    await Task.Delay(TimeSpan.FromSeconds(seconds + 1));
    return 0;
}

if (args.Contains("--index-only"))
{
    using var db = new CabinetNight.Data.Db(Path.Combine(baseline.DataDir, "cabinet-night.db"));
    var idx = new CabinetNight.Indexer.IndexerService(db, () => baseline, log);
    await idx.RunAsync(cts.Token);
    Console.WriteLine($"Indexed {idx.Status.Games} games into {baseline.DataDir}. {idx.Status.Error}");
    return idx.Status.Error is null ? 0 : 1;
}

if (!standalone && SocketIoTransport.FromEnvironment(baseline.DataDir) is { } sio)
{
    log.LogInformation("Starting as HyperHQ plugin (Socket.IO)");
    var host = new PluginHost(sio, () => baseline);
    sio.OnReady = () => host.App?.NotifyLinkReadyAsync() ?? Task.CompletedTask;
    try { await sio.RunAsync(host, cts.Token); }
    catch (OperationCanceledException) { }
    if (host.App is not null) await host.App.DisposeAsync();
    await sio.DisposeAsync();
    return 0;
}

if (!standalone && Console.IsInputRedirected)
{
    log.LogInformation("Starting as HyperHQ plugin (stdio)");
    var host = new PluginHost(null, () => baseline);
    try { await StdioTransport.RunAsync(host, cts.Token); }
    catch (OperationCanceledException) { }
    if (host.App is not null) await host.App.DisposeAsync();
    return 0;
}

await using var app = new CabinetApp(baseline, link: null);
await app.StartAsync(cts.Token);
var info = app.GetJoinInfo();
Console.WriteLine();
Console.WriteLine("  CABINET NIGHT  ·  arcade party companion" + (app.Settings.Mock ? "  ·  MOCK MODE" : ""));
Console.WriteLine();
Console.WriteLine(CabinetApp.QrAscii(info.LanUrls[0]));
Console.WriteLine($"  Join:   {info.LanUrls[0].Split('#')[0]}");
foreach (var extra in info.LanUrls.Skip(1)) Console.WriteLine($"          {extra.Split('#')[0]}");
Console.WriteLine($"  PIN:    {info.Pin}");
Console.WriteLine($"  Host:   http://localhost:{app.Settings.LanPort}/host   (host PIN {info.HostPin} from other devices)");
Console.WriteLine($"  Data:   {app.Settings.DataDir}");
if (app.Settings.RemoteAccess) Console.WriteLine("  Remote: starting Cloudflare quick tunnel… the link appears on /host");
Console.WriteLine();
Console.WriteLine("  Ctrl+C to stop.");
try { await Task.Delay(Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { }
Console.WriteLine("Stopping…");
return 0;
