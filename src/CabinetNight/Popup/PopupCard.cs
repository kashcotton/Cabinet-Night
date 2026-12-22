using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.FileProviders;
using QRCoder;
using SkiaSharp;

namespace CabinetNight.Popup;

public static partial class PopupCard
{
    static readonly SKColor Navy = SKColor.Parse("#0A0915");
    static readonly SKColor Surface = SKColor.Parse("#171724");
    static readonly SKColor Cyan = SKColor.Parse("#00F0FF");
    static readonly SKColor White = SKColor.Parse("#FAFAFF");
    static readonly SKColor Muted = SKColor.Parse("#A4A3B8");
    static readonly SKColor Periwinkle = SKColor.Parse("#8B92FF");
    static readonly SKColor Violet = SKColor.Parse("#A573D1");

    static SKTypeface? _display, _text;
    static SKTypeface Display => _display ??= LoadFont("CabinetNight.Popup.Oxanium-Bold.ttf");
    static SKTypeface Text => _text ??= LoadFont("CabinetNight.Popup.Inter-SemiBold.ttf");

    static SKTypeface LoadFont(string resource)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        return s is null ? SKTypeface.Default : SKTypeface.FromStream(s) ?? SKTypeface.Default;
    }

    static readonly SKColor Magenta = SKColor.Parse("#FF007F");
    static readonly SKColor Gold = SKColor.Parse("#FFDA64");
    static readonly SKColor[] SlotColors = [Cyan, Magenta, Gold, Periwinkle];

    static SKBitmap NewCanvas(int height, out SKCanvas c, out int w, out int h, out float u)
    {
        h = Math.Clamp(height, 320, 2000);
        w = (int)(h * 0.72);
        u = h / 100f;
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        c = new SKCanvas(bmp);
        c.Clear(SKColors.Transparent);
        return bmp;
    }

    static void DrawFrame(SKCanvas c, int w, int h, float u)
    {
        var card = new SKRoundRect(new SKRect(u * 2, u * 2, w - u * 2, h - u * 2), u * 4.2f);
        using (var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 150), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, u * 1.2f) })
        {
            c.Save(); c.Translate(0, u * 0.6f); c.DrawRoundRect(card, shadow); c.Restore();
        }
        using (var fill = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h), [SKColor.Parse("#1B1830"), Navy], SKShaderTileMode.Clamp) })
            c.DrawRoundRect(card, fill);
        using (var edge = new SKPaint { Color = Cyan, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2, u * 0.45f) })
            c.DrawRoundRect(card, edge);

        var logo = LoadLogo();
        if (logo is not null)
        {
            var lw = w - u * 12;
            var scale = lw / logo.Value.Width;
            c.Save();
            c.Translate(u * 6, u * 3.5f);
            c.Scale(scale);
            DrawSvg(c, logo.Value.Root, skipBackground: true);
            c.Restore();
        }
    }

    public static SKBitmap RenderUpNext(string gameTitle, string? system, IReadOnlyList<string> players, int height)
    {
        var bmp = NewCanvas(height, out var canvas, out var w, out var h, out var u);
        using var c = canvas;
        DrawFrame(c, w, h, u);

        using var labelFont = new SKFont(Display, u * 3.6f);
        using var cyanPaint = new SKPaint { Color = Cyan, IsAntialias = true };
        c.DrawText("UP NEXT", w / 2f, u * 30f, SKTextAlign.Center, labelFont, cyanPaint);

        using var titleFont = new SKFont(Display, u * 7.4f);
        using var whitePaint = new SKPaint { Color = White, IsAntialias = true };
        var maxWidth = w - u * 14;
        var title = gameTitle.ToUpperInvariant();
        var lines = Wrap(title, titleFont, maxWidth, 3);
        while (titleFont.Size > u * 4.6f && (lines.Count > 2 || lines.Any(l => titleFont.MeasureText(l) > maxWidth)))
        {
            titleFont.Size -= u * 0.3f;
            lines = Wrap(title, titleFont, maxWidth, 3);
        }
        var y = u * 40f;
        foreach (var line in lines)
        {
            c.DrawText(line, w / 2f, y, SKTextAlign.Center, titleFont, whitePaint);
            y += titleFont.Size * 1.08f;
        }

        using var mutedPaint = new SKPaint { Color = Muted, IsAntialias = true };
        if (!string.IsNullOrWhiteSpace(system))
        {
            using var systemFont = new SKFont(Text, u * 2.8f);
            c.DrawText(system, w / 2f, y + u * 0.2f, SKTextAlign.Center, systemFont, mutedPaint);
            y += u * 4f;
        }

        var shown = players.Take(4).ToList();
        var rowHeight = u * 8.2f;
        var rowTop = Math.Max(y + u * 2f, u * 89f - rowHeight * shown.Count);
        using var slotFont = new SKFont(Display, u * 3.2f);
        using var nameFont = new SKFont(Display, u * 4.6f);
        using var inkPaint = new SKPaint { Color = Navy, IsAntialias = true };
        using var rowFill = new SKPaint { Color = Surface, IsAntialias = true };
        for (var i = 0; i < shown.Count; i++)
        {
            var top = rowTop + i * rowHeight;
            var bottom = top + rowHeight - u * 1.6f;
            var row = new SKRoundRect(new SKRect(u * 7, top, w - u * 7, bottom), u * 3f);
            c.DrawRoundRect(row, rowFill);
            using (var rowEdge = new SKPaint { Color = SlotColors[i].WithAlpha(150), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.5f, u * 0.3f) })
                c.DrawRoundRect(row, rowEdge);
            var badge = new SKRoundRect(new SKRect(u * 8.4f, top + u * 1.3f, u * 16.4f, bottom - u * 1.3f), u * 2.2f);
            using (var badgeFill = new SKPaint { Color = SlotColors[i], IsAntialias = true })
                c.DrawRoundRect(badge, badgeFill);
            var mid = (top + bottom) / 2f;
            c.DrawText($"P{i + 1}", badge.Rect.MidX, mid + slotFont.Size * 0.36f, SKTextAlign.Center, slotFont, inkPaint);
            var name = shown[i].ToUpperInvariant();
            var nameMax = w - u * 27;
            while (nameFont.MeasureText(name) > nameMax && name.Length > 1) name = name[..^1];
            c.DrawText(name, u * 19.5f, mid + nameFont.Size * 0.36f, SKTextAlign.Left, nameFont, whitePaint);
        }

        using var footFont = new SKFont(Text, u * 2.7f);
        var footer = shown.Count > 1 ? "PLAYERS, HEAD TO THE CABINET" : "HEAD TO THE CABINET";
        c.DrawText(footer, w / 2f, u * 95f, SKTextAlign.Center, footFont, mutedPaint);
        return bmp;
    }

    static List<string> Wrap(string text, SKFont font, float maxWidth, int maxLines)
    {
        var lines = new List<string>();
        var current = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length == 0 || font.MeasureText(candidate) <= maxWidth) { current = candidate; continue; }
            lines.Add(current);
            current = word;
        }
        if (current.Length > 0) lines.Add(current);
        if (lines.Count <= maxLines) return lines;
        lines = lines.Take(maxLines).ToList();
        var last = lines[^1];
        while (last.Length > 1 && font.MeasureText(last + "…") > maxWidth) last = last[..^1];
        lines[^1] = last.TrimEnd() + "…";
        return lines;
    }

    public static SKBitmap Render(string joinUrl, string pin, string? headline, int height)
    {
        var bmp = NewCanvas(height, out var canvas, out var w, out var h, out var u);
        using var c = canvas;
        DrawFrame(c, w, h, u);

        var y = u * 30.5f;
        using var title = new SKFont(Display, u * 6.2f);
        using var whitePaint = new SKPaint { Color = White, IsAntialias = true };
        var headlineText = (headline ?? "Scan to join").ToUpperInvariant();
        while (title.MeasureText(headlineText) > w - u * 14 && title.Size > u * 4) title.Size -= u * 0.3f;
        c.DrawText(headlineText, w / 2f, y, SKTextAlign.Center, title, whitePaint);

        var qrSize = u * 43f;
        var qrRect = SKRect.Create((w - qrSize) / 2f, u * 34.5f, qrSize, qrSize);
        using (var tile = new SKPaint { Color = White, IsAntialias = true })
            c.DrawRoundRect(new SKRoundRect(qrRect, u * 2.4f), tile);
        DrawQr(c, joinUrl, SKRect.Inflate(qrRect, -u * 2.2f, -u * 2.2f));

        var pinY = u * 90f;
        using var label = new SKFont(Text, u * 2.7f);
        using var mutedPaint = new SKPaint { Color = Muted, IsAntialias = true };
        using var pinFont = new SKFont(Display, u * 7.6f);
        var pinSpaced = string.Join(" ", pin.ToCharArray());
        using var pinPaint = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(w * 0.3f, 0), new SKPoint(w * 0.7f, 0), [Periwinkle, Violet], SKShaderTileMode.Clamp),
        };
        c.DrawText("ROOM PIN", w / 2f, u * 81.8f, SKTextAlign.Center, label, mutedPaint);
        c.DrawText(pinSpaced, w / 2f, pinY, SKTextAlign.Center, pinFont, pinPaint);

        var url = joinUrl.Split('#')[0].Replace("http://", "").TrimEnd('/');
        using var urlFont = new SKFont(Text, u * 2.5f);
        c.DrawText(url, w / 2f, u * 95.2f, SKTextAlign.Center, urlFont, mutedPaint);
        return bmp;
    }

    static void DrawQr(SKCanvas c, string text, SKRect into)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var m = data.ModuleMatrix;
        const int quiet = 4;
        var n = m.Count - quiet * 2;
        var cell = MathF.Floor(Math.Min(into.Width, into.Height) / n);
        var size = cell * n;
        var ox = MathF.Round(into.MidX - size / 2);
        var oy = MathF.Round(into.MidY - size / 2);
        using var p = new SKPaint { Color = Navy, IsAntialias = false };
        for (var r = 0; r < n; r++)
            for (var col = 0; col < n; col++)
                if (m[r + quiet][col + quiet])
                    c.DrawRect(ox + col * cell, oy + r * cell, cell, cell, p);
    }

    record struct Svg(XElement Root, float Width, float Height);

    static Svg? _logo;
    static Svg? LoadLogo()
    {
        if (_logo is not null) return _logo;
        try
        {
            var files = new ManifestEmbeddedFileProvider(Assembly.GetExecutingAssembly(), "wwwroot");
            var f = files.GetFileInfo("brand/CabinetNight-Horizontal.svg");
            if (!f.Exists) return null;
            using var s = f.CreateReadStream();
            var doc = XDocument.Load(s);
            var root = doc.Root!;
            var vb = ((string?)root.Attribute("viewBox") ?? "0 0 1350 480").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();
            return _logo = new Svg(root, vb[2], vb[3]);
        }
        catch { return null; }
    }

    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(translate|scale|skewX|skewY|rotate)\(([^)]*)\)")]
    private static partial Regex TransformRx();

    static void DrawSvg(SKCanvas c, XElement el, bool skipBackground)
    {
        foreach (var child in el.Elements())
        {
            var name = child.Name.LocalName;
            c.Save();
            if ((string?)child.Attribute("transform") is { } tf) ApplyTransform(c, tf);
            switch (name)
            {
                case "g":
                    DrawSvg(c, child, skipBackground);
                    break;
                case "path":
                {
                    var d = (string?)child.Attribute("d");
                    using var path = d is null ? null : SKPath.ParseSvgPathData(d);
                    if (path is not null)
                    {
                        if ((string?)child.Attribute("fill-rule") == "evenodd") path.FillType = SKPathFillType.EvenOdd;
                        using var p = Fill(child);
                        c.DrawPath(path, p);
                    }
                    break;
                }
                case "circle":
                {
                    using var p = Fill(child);
                    c.DrawCircle(F((string?)child.Attribute("cx") ?? "0"), F((string?)child.Attribute("cy") ?? "0"), F((string?)child.Attribute("r") ?? "0"), p);
                    break;
                }
                case "rect" when !skipBackground:
                {
                    using var p = Fill(child);
                    c.DrawRect(F((string?)child.Attribute("x") ?? "0"), F((string?)child.Attribute("y") ?? "0"),
                        F(((string?)child.Attribute("width") ?? "0").Replace("%", "")), F(((string?)child.Attribute("height") ?? "0").Replace("%", "")), p);
                    break;
                }
            }
            c.Restore();
        }
    }

    static SKPaint Fill(XElement e) => new()
    {
        IsAntialias = true,
        Color = SKColor.TryParse((string?)e.Attribute("fill") ?? "#000", out var col) ? col : SKColors.Black,
    };

    static void ApplyTransform(SKCanvas c, string tf)
    {
        foreach (Match m in TransformRx().Matches(tf))
        {
            var args = m.Groups[2].Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();
            switch (m.Groups[1].Value)
            {
                case "translate": c.Translate(args[0], args.Length > 1 ? args[1] : 0); break;
                case "scale": c.Scale(args[0], args.Length > 1 ? args[1] : args[0]); break;
                case "skewX": c.Skew(MathF.Tan(args[0] * MathF.PI / 180f), 0); break;
                case "skewY": c.Skew(0, MathF.Tan(args[0] * MathF.PI / 180f)); break;
                case "rotate": c.RotateDegrees(args[0]); break;
            }
        }
    }
}
