using System.Xml;

namespace Fast.Read;

/// <summary>Reading XML that nobody has checked (section 4).</summary>
internal static class Xml
{
    public const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public const string Math = "http://schemas.openxmlformats.org/officeDocument/2006/math";

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CheckCharacters = true,
        CloseInput = true,
    };

    /// <summary>Hands every element, text and end of the part to <paramref name="use"/>, and turns bad XML into a refusal.</summary>
    public static void Read(Package package, string part, Limits limits, Action<XmlReader> use)
    {
        try
        {
            var settings = Settings.Clone();
            settings.MaxCharactersInDocument = limits.Part;
            using var reader = XmlReader.Create(package.Open(part), settings);
            while (reader.Read())
            {
                if (reader.Depth > Limits.Depth) throw new RefusedException(Refusal.TooLarge);
                use(reader);
            }
        }
        catch (XmlException) { throw RefusedException.Damaged; }
    }

    public static bool Is(this XmlReader reader, string name, string space) => reader.LocalName == name && reader.NamespaceURI == space;

    /// <summary>An attribute that is on when it is there without a value.</summary>
    public static bool IsOn(this XmlReader reader, string? space = null) =>
        (space is null ? reader.GetAttribute("val") : reader.GetAttribute("val", space)) is null or "1" or "true" or "on";

    public static bool IsTrue(string? value) => value is "1" or "true" or "on";

    public static int Number(string? text, int otherwise = 0) =>
        int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : otherwise;
}

/// <summary>
/// Which parts of an <c>mc:AlternateContent</c> are read: the first choice whose namespaces are known, otherwise the
/// fallback. Asked for every element before anything else looks at it.
/// </summary>
/// <param name="unread">Told what the choices required when nothing was read, so that the place does not look empty.</param>
internal sealed class Alternatives(Action<string> unread, params string[] known)
{
    private const string Space = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private readonly Stack<(bool Taken, OrderedDictionary<string, bool>? Required)> _open = new();
    private int _skipBelow = -1;

    /// <summary>Whether this node belongs to an alternative that is not read, or is one of the marks around them.</summary>
    public bool Skips(XmlReader reader)
    {
        if (_skipBelow >= 0)
        {
            if (reader.Depth > _skipBelow) return true;
            // The end of the element that was left out.
            var left = reader.Depth == _skipBelow && reader.NodeType == XmlNodeType.EndElement;
            _skipBelow = -1;
            if (left) return true;
        }
        if (reader.NamespaceURI != Space) return false;
        var start = reader.NodeType == XmlNodeType.Element;
        switch (reader.LocalName)
        {
            case "AlternateContent" when start && !reader.IsEmptyElement: _open.Push(default); break;
            case "AlternateContent" when !start:
                if (_open.TryPop(out var done) && !done.Taken) unread(done.Required is null ? "" : string.Join(' ', done.Required.Keys));
                break;
            case "Choice" or "Fallback" when start && _open.TryPop(out var content):
                var read = !content.Taken && (reader.LocalName == "Fallback" || Known(reader));
                if (!read && !content.Taken && reader.LocalName == "Choice")
                {
                    content.Required ??= [];
                    foreach (var name in Required(reader)) content.Required.TryAdd(reader.LookupNamespace(name) ?? name, true);
                }
                _open.Push((content.Taken || read, content.Required));
                if (!read && !reader.IsEmptyElement) _skipBelow = reader.Depth;
                break;
        }
        return true;
    }

    private static string[] Required(XmlReader reader) => (reader.GetAttribute("Requires") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private bool Known(XmlReader reader) =>
        Required(reader) is { Length: > 0 } names && names.All(n => reader.LookupNamespace(n) is { } space && known.Contains(space));
}

/// <summary>What a part refers to. Names are only looked up in the package, never used on a disk.</summary>
internal sealed class Links
{
    private readonly Dictionary<string, (string Kind, string Target, bool Outside)> _byId = [];

    private Links() { }

    public static Links Of(Package package, string part, Limits limits)
    {
        var cut = part.LastIndexOf('/') + 1;
        var file = $"{part[..cut]}_rels/{part[cut..]}.rels";
        return package.Has(file) ? In(package, file, part[..cut], limits) : new();
    }

    /// <summary>What one file with links has that lies outside the document.</summary>
    public static IEnumerable<(string Kind, string Target)> OutsideOf(Package package, string file, Limits limits) =>
        In(package, file, "", limits)._byId.Values.Where(l => l.Outside).Select(l => (l.Kind, l.Target));

    private static Links In(Package package, string file, string folder, Limits limits)
    {
        const string space = "http://schemas.openxmlformats.org/package/2006/relationships";
        var links = new Links();
        Xml.Read(package, file, limits, reader =>
        {
            if (reader.NodeType != XmlNodeType.Element || !reader.Is("Relationship", space)) return;
            if (reader.GetAttribute("Id") is not { } id || reader.GetAttribute("Target") is not { } target) return;
            var kind = reader.GetAttribute("Type") ?? "";
            // The strict form has other names for the same kinds. Nothing else of it is understood.
            if (kind.StartsWith("http://purl.oclc.org/ooxml/", StringComparison.Ordinal)) throw new RefusedException(Refusal.Unknown);
            var outside = reader.GetAttribute("TargetMode") == "External";
            // Two links with one id could be read in two ways.
            if (!links._byId.TryAdd(id, (kind[(kind.LastIndexOf('/') + 1)..], outside ? target : Resolve(folder, target), outside))) throw RefusedException.Damaged;
        });
        return links;
    }

    public string? Target(string? id) => id is not null && _byId.TryGetValue(id, out var link) ? link.Target : null;

    /// <summary>The parts of one kind that exist, in the order of the file.</summary>
    public IEnumerable<(string Id, string Part)> Inside(Package package, string kind) =>
        _byId.Where(l => l.Value.Kind == kind && !l.Value.Outside && package.Has(l.Value.Target)).Select(l => (l.Key, l.Value.Target));

    private static string Resolve(string folder, string target)
    {
        var parts = new List<string>();
        foreach (var part in (target.StartsWith('/') ? target : folder + target).Split('/'))
        {
            if (part == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else if (part is not ("" or "." or "..")) parts.Add(part);
        }
        return string.Join('/', parts);
    }
}
