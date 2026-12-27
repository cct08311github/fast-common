using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
/// <param name="unread">
/// Told, at the end of an AlternateContent with a choice that was passed over because it is not known, what such choices
/// required and the sum of what they held, so that a difference in them is not lost.
/// </param>
internal sealed class Alternatives(Action<string> unread, params string[] known)
{
    private const string Space = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private sealed class Content
    {
        public required int Depth;
        public bool Taken, Fallback;
        public PassedOver? Unknown;
    }

    private readonly Stack<Content> _open = new();
    private PassedOver? _summed;
    private int _skipBelow = -1;

    /// <summary>For the main part of a workbook, where the folder of the file alone is nothing to tell of.</summary>
    public bool IgnoresFolder { get; init; }

    /// <summary>Whether this node belongs to an alternative that is not read, or is one of the marks around them.</summary>
    public bool Skips(XmlReader reader)
    {
        if (_skipBelow >= 0)
        {
            if (reader.Depth > _skipBelow)
            {
                _summed?.Node(reader);
                return true;
            }
            // The end of the element that was left out.
            var left = reader.Depth == _skipBelow && reader.NodeType == XmlNodeType.EndElement;
            _skipBelow = -1;
            if (left) return true;
        }
        var start = reader.NodeType == XmlNodeType.Element;
        // The alternatives and nothing else stand directly in an AlternateContent; anywhere else programs could differ in
        // what they read. Only what is read is checked.
        if (start && (_open.TryPeek(out var around) && reader.Depth == around.Depth + 1) != (reader.NamespaceURI == Space && reader.LocalName is "Choice" or "Fallback"))
            throw RefusedException.Damaged;
        if (reader.NamespaceURI != Space) return false;
        switch (reader.LocalName)
        {
            case "AlternateContent" when start && !reader.IsEmptyElement: _open.Push(new() { Depth = reader.Depth }); break;
            case "AlternateContent" when !start:
                if (!_open.TryPop(out var done) || done.Unknown is not { } passed) break;
                using (passed)
                    if (!IgnoresFolder || done.Taken || !passed.OnlyFolder) unread(passed.Note());
                break;
            case "Choice" or "Fallback" when start:
                var content = _open.Peek();
                var fallback = reader.LocalName == "Fallback";
                // Behind the fallback, programs could differ in which of the two they take.
                if (content.Fallback) throw RefusedException.Damaged;
                content.Fallback |= fallback;
                var read = !content.Taken && (fallback || Known(reader));
                PassedOver? unknown = null;
                if (!read && !content.Taken && !fallback) (unknown = content.Unknown ??= new()).Choice(reader);
                content.Taken |= read;
                if (!read && !reader.IsEmptyElement) (_skipBelow, _summed) = (reader.Depth, unknown);
                break;
        }
        return true;
    }

    private static string[] Required(XmlReader reader) => (reader.GetAttribute("Requires") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The namespaces a choice requires; a prefix that is not declared stands for itself.</summary>
    private static string[] Spaces(XmlReader reader) => [.. Required(reader).Select(n => reader.LookupNamespace(n) ?? n)];

    private bool Known(XmlReader reader) =>
        Required(reader) is { Length: > 0 } names && names.All(n => reader.LookupNamespace(n) is { } space && known.Contains(space));

    /// <summary>The choices of one AlternateContent that are passed over because they are not known.</summary>
    private sealed class PassedOver : IDisposable
    {
        private const string Folder = "http://schemas.microsoft.com/office/spreadsheetml/2010/11/ac";

        // Fed node by node: what is passed over can be as large as a part.
        private readonly IncrementalHash _sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly OrderedDictionary<string, bool> _required = [];
        private bool _folder, _more;

        public bool OnlyFolder => _folder && !_more;

        // Every record starts with its kind, and every text and list with its length, so that no two contents give the same bytes.
        public void Choice(XmlReader reader)
        {
            var spaces = Spaces(reader);
            foreach (var space in spaces) _required.TryAdd(space, true);
            Number(1);
            List(spaces);
        }

        public void Node(XmlReader reader)
        {
            var element = reader.NodeType == XmlNodeType.Element;
            if (element && reader.IsEmptyElement && reader.Is("absPath", Folder)) _folder = true;
            else if (reader.NodeType is not (XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)) _more = true;
            Number(2);
            Number((int)reader.NodeType);
            Name(reader);
            if (!element) return;
            Number(reader.IsEmptyElement ? 1 : 0);
            Number(reader.AttributeCount);
            for (var i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                Name(reader);
            }
            reader.MoveToElement();
            // Its prefixes may be declared outside of what is summed here.
            if (reader.Is("Choice", Space)) List(Spaces(reader));
        }

        public string Note()
        {
            var sum = Convert.ToHexStringLower(_sum.GetHashAndReset());
            return _required.Count > 0 ? $"{string.Join(' ', _required.Keys)} {sum}" : sum;
        }

        public void Dispose() => _sum.Dispose();

        private void Name(XmlReader reader)
        {
            Text(reader.Name);
            Text(reader.NamespaceURI);
            Text(reader.Value);
        }

        private void List(string[] texts)
        {
            Number(texts.Length);
            foreach (var text in texts) Text(text);
        }

        private void Number(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            _sum.AppendData(bytes);
        }

        /// <summary>As it is in memory, so that no copy of a long text is made.</summary>
        private void Text(string text)
        {
            Number(text.Length);
            _sum.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));
        }
    }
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
