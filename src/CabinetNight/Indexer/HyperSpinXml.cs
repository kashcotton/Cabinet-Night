using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CabinetNight.Indexer;

public sealed record XmlGame(
    string Name, string Title, string? Year, string? Manufacturer, string? Genre, string? Rating, string? Players);

public static partial class HyperSpinXml
{
    public static IReadOnlyList<string> ReadSystems(string databasesDir)
    {
        var result = new List<string>();
        var mainMenu = FileIn(DirIn(databasesDir, "Main Menu"), "Main Menu.xml");
        if (mainMenu is not null && TryLoad(mainMenu) is { } doc)
        {
            foreach (var g in doc.Descendants("game"))
            {
                var name = (string?)g.Attribute("name");
                if (string.IsNullOrWhiteSpace(name) || IsDisabled(g)) continue;
                if (DirIn(databasesDir, name) is { } d && FileIn(d, name + ".xml") is not null) result.Add(name.Trim());
            }
        }
        if (result.Count > 0) return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (!Directory.Exists(databasesDir)) return result;
        foreach (var d in Directory.EnumerateDirectories(databasesDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(d);
            if (name.Equals("Main Menu", StringComparison.OrdinalIgnoreCase)) continue;
            if (FileIn(d, name + ".xml") is not null) result.Add(name);
        }
        return result;
    }

    public static string? SystemXmlPath(string databasesDir, string system) =>
        DirIn(databasesDir, system) is { } d ? FileIn(d, system + ".xml") : null;

    public static IReadOnlyList<XmlGame> ReadGames(string xmlPath)
    {
        var doc = TryLoad(xmlPath) ?? throw new InvalidDataException($"Could not parse {xmlPath}");
        return ParseGames(doc);
    }

    public static IReadOnlyList<XmlGame> ParseGames(XDocument doc)
    {
        var list = new List<XmlGame>();
        foreach (var g in doc.Descendants("game"))
        {
            var name = ((string?)g.Attribute("name"))?.Trim();
            if (string.IsNullOrEmpty(name) || IsDisabled(g)) continue;
            string? El(string n) => g.Element(n)?.Value is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
            list.Add(new XmlGame(name, El("description") ?? name, El("year"), El("manufacturer"), El("genre"), El("rating"),
                El("players") ?? El("player")));
        }
        return list;
    }

    static bool IsDisabled(XElement g) =>
        (g.Element("enabled")?.Value ?? (string?)g.Attribute("enabled"))?.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) == true;

    internal static XDocument? TryLoad(string path)
    {
        var text = File.ReadAllText(path);
        return TryParse(text) ?? TryParse(FixBareAmpersands().Replace(text, "&amp;"));
    }

    internal static XDocument? TryParse(string text)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                CheckCharacters = false,
            };
            using var sr = new StringReader(text.TrimStart('\uFEFF'));
            using var xr = XmlReader.Create(sr, settings);
            return XDocument.Load(xr);
        }
        catch (XmlException) { return null; }
    }

    [GeneratedRegex(@"&(?!(amp|lt|gt|quot|apos|#\d+|#x[0-9a-fA-F]+);)")]
    private static partial Regex FixBareAmpersands();

    internal static string? DirIn(string parent, string name)
    {
        if (!Directory.Exists(parent)) return null;
        var exact = Path.Combine(parent, name);
        if (Directory.Exists(exact)) return exact;
        return Directory.EnumerateDirectories(parent).FirstOrDefault(d => Path.GetFileName(d).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    internal static string? FileIn(string? parent, string name)
    {
        if (parent is null || !Directory.Exists(parent)) return null;
        var exact = Path.Combine(parent, name);
        if (File.Exists(exact)) return exact;
        return Directory.EnumerateFiles(parent).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    internal static string? ResolveRel(string root, string rel)
    {
        string? cur = root;
        foreach (var seg in rel.Split('/', '\\'))
        {
            cur = DirIn(cur, seg);
            if (cur is null) return null;
        }
        return cur;
    }
}
