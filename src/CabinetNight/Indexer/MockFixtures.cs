using System.Security;
using System.Text;
using SkiaSharp;

namespace CabinetNight.Indexer;

public static class MockFixtures
{
    public sealed record Paths(string DatabasesDir, string MediaRoot);

    static readonly (string System, string[] Games)[] Library =
    [
        ("Arcade", ["Neon Drift", "Pixel Knights", "Laser Lanes", "Turbo Moles", "Star Courier", "Bubble Siege", "Mecha Tag", "Ghost Kitchen", "Volt Runner", "Comet Crew"]),
        ("Nintendo Entertainment System", ["Castle Cartographer", "Frog Prince Rally", "Moon Miner", "Brick Wizard", "Ninja Postman", "Lava Golf", "Robo Rodeo", "Tiny Tanks"]),
        ("Sega Genesis", ["Hyper Hedgerow", "Sushi Sprint", "Blade Lagoon", "Street Shuffle", "Gravity Garage", "Thunder Fins", "Orbital Bowling"]),
    ];

    static readonly SKColor[] Palette =
    [
        new(0x00, 0xF0, 0xFF), new(0xFF, 0x00, 0x7F), new(0x7B, 0x2C, 0xBF), new(0x8B, 0x92, 0xFF), new(0xFF, 0xDA, 0x64), new(0xA5, 0x73, 0xD1),
    ];

    public static Paths Ensure(string root)
    {
        var dbDir = Path.Combine(root, "Databases");
        var media = Path.Combine(root, "Media");
        var marker = Path.Combine(root, ".fixtures-v1");
        if (File.Exists(marker)) return new Paths(dbDir, media);

        Directory.CreateDirectory(Path.Combine(dbDir, "Main Menu"));
        var main = new StringBuilder("<?xml version=\"1.0\"?>\n<menu>\n");
        foreach (var (system, _) in Library) main.Append($"  <game name=\"{SecurityElement.Escape(system)}\"/>\n");
        main.Append("</menu>\n");
        File.WriteAllText(Path.Combine(dbDir, "Main Menu", "Main Menu.xml"), main.ToString());

        var n = 0;
        foreach (var (system, games) in Library)
        {
            var sysDir = Directory.CreateDirectory(Path.Combine(dbDir, system)).FullName;
            var xml = new StringBuilder("<?xml version=\"1.0\"?>\n<menu>\n  <header><listname>" + SecurityElement.Escape(system) + "</listname></header>\n");
            for (var i = 0; i < games.Length; i++, n++)
            {
                var title = games[i];
                var rom = title.ToLowerInvariant().Replace(" ", "");
                xml.Append($"""
                      <game name="{rom}" index="" image="">
                        <description>{SecurityElement.Escape(title)}</description>
                        <manufacturer>Mock Games Co.</manufacturer>
                        <year>{1983 + n % 14}</year>
                        <genre>{new[] { "Action", "Racing", "Puzzle", "Platform", "Shooter", "Sports" }[n % 6]}</genre>
                        <rating>Everyone</rating>
                        <players>{new[] { "2", "4", "1", "2", "1-4", "2" }[n % 6]}</players>
                        <enabled>Yes</enabled>
                      </game>

                    """);
                var color = Palette[n % Palette.Length];
                var hyperspinLayout = system == "Arcade";
                var wheelDir = hyperspinLayout ? Path.Combine(media, system, "Images", "Wheel") : Path.Combine(media, system, "Wheel");
                var artDir = hyperspinLayout ? Path.Combine(media, system, "Images", "Artwork1") : Path.Combine(media, system, "Box");
                if (n % 5 != 3) WheelPng(Path.Combine(wheelDir, rom + ".png"), title, color);
                if (n % 4 != 2) ArtPng(Path.Combine(artDir, rom + ".png"), title, color, system);
            }
            xml.Append("  <game name=\"cats&dogs\"><description>Cats & Dogs Deluxe</description><year>1991</year><enabled>Yes</enabled></game>\n");
            xml.Append("  <game name=\"hiddengame\"><description>Disabled Game</description><enabled>No</enabled></game>\n");
            xml.Append("</menu>\n");
            File.WriteAllText(Path.Combine(sysDir, system + ".xml"), xml.ToString());
        }

        File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
        return new Paths(dbDir, media);
    }

    static SKFont Font(float size) => new(SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default, size);

    static void WheelPng(string path, string title, SKColor color)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var surface = SKSurface.Create(new SKImageInfo(800, 300, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        using var font = Font(84);
        using var stroke = new SKPaint { Color = new SKColor(0x0A, 0x09, 0x15), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 14 };
        using var fill = new SKPaint { Color = color, IsAntialias = true };
        var text = title.ToUpperInvariant();
        while (font.MeasureText(text) > 760 && font.Size > 30) font.Size -= 4;
        var x = (800 - font.MeasureText(text)) / 2;
        c.DrawText(text, x, 185, SKTextAlign.Left, font, stroke);
        c.DrawText(text, x, 185, SKTextAlign.Left, font, fill);
        Save(surface, path);
    }

    static void ArtPng(string path, string title, SKColor color, string system)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var surface = SKSurface.Create(new SKImageInfo(600, 800));
        var c = surface.Canvas;
        using var bg = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(600, 800),
                [color, new SKColor(0x19, 0x17, 0x25)], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, 0, 600, 800, bg);
        using var grid = new SKPaint { Color = new SKColor(255, 255, 255, 28), StrokeWidth = 2 };
        for (var y = 420; y < 800; y += 36) c.DrawLine(0, y, 600, y, grid);
        for (var x = -600; x < 1200; x += 60) c.DrawLine(300, 420, x, 800, grid);
        using var sun = new SKPaint { Color = new SKColor(0xFF, 0xDA, 0x64, 220), IsAntialias = true };
        c.DrawCircle(300, 380, 120, sun);
        using var font = Font(56);
        using var white = new SKPaint { Color = new SKColor(0xFA, 0xFA, 0xFF), IsAntialias = true };
        var words = title.ToUpperInvariant().Split(' ');
        var y0 = 130f;
        foreach (var w in words)
        {
            while (font.MeasureText(w) > 540 && font.Size > 24) font.Size -= 4;
            c.DrawText(w, (600 - font.MeasureText(w)) / 2, y0, SKTextAlign.Left, font, white);
            y0 += font.Size + 6;
        }
        using var small = Font(22);
        using var dim = new SKPaint { Color = new SKColor(255, 255, 255, 170), IsAntialias = true };
        var label = system.ToUpperInvariant() + " · MOCK";
        c.DrawText(label, (600 - small.MeasureText(label)) / 2, 770, SKTextAlign.Left, small, dim);
        Save(surface, path);
    }

    static void Save(SKSurface surface, string path)
    {
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }
}
