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
    /// <param name="root">
    /// Whether the first element is that of the kind of the part. Another one, also in the strict form, would be read
    /// as an empty part.
    /// </param>
    public static void Read(Package package, string part, Limits limits, Func<XmlReader, bool> root, Action<XmlReader> use)
    {
        try
        {
            var settings = Settings.Clone();
            settings.MaxCharactersInDocument = limits.Part;
            settings.NameTable = new Names();
            using var reader = XmlReader.Create(package.Open(part), settings);
            var rooted = false;
            while (reader.Read())
            {
                if (reader.Depth > Limits.Depth) throw new RefusedException(Refusal.TooLarge);
                if (!rooted && reader.NodeType == XmlNodeType.Element)
                {
                    rooted = true;
                    if (!root(reader)) throw new RefusedException(Refusal.Unknown);
                }
                use(reader);
            }
        }
        catch (XmlException) { throw RefusedException.Damaged; }
    }

    /// <summary>
    /// The names of one part. The reader keeps every different one, also those of the attributes of one element, so
    /// their number is a limit as well.
    /// </summary>
    private sealed class Names : XmlNameTable
    {
        private readonly NameTable _names = new();
        private int _count;

        public override string Add(string array) => _names.Get(array) ?? New(_names.Add(array));

        public override string Add(char[] array, int offset, int length) => _names.Get(array, offset, length) ?? New(_names.Add(array, offset, length));

        public override string? Get(string array) => _names.Get(array);

        public override string? Get(char[] array, int offset, int length) => _names.Get(array, offset, length);

        private string New(string name)
        {
            Limits.Keep(_count++);
            return name;
        }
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
/// fallback. Asked for every element before anything else looks at it. One instance for each part.
/// </summary>
/// <param name="unread">
/// Told, at the end of an AlternateContent, each namespace not known here that a passed over choice required and that
/// was not told before; empty for a choice that names none.
/// </param>
internal sealed class Alternatives(Action<string> unread, params string[] known)
{
    private const string Space = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private const string Folder = "http://schemas.microsoft.com/office/spreadsheetml/2010/11/ac";
    /// <summary>What Excel requires for the choice that holds the folder.</summary>
    private const string ForFolder = "http://schemas.microsoft.com/office/spreadsheetml/2010/11/main";
    /// <summary>Far more namespaces than a choice of any program requires.</summary>
    private const int MostRequired = 100;

    private sealed class Content
    {
        public required int Depth;
        public bool Taken, Fallback;
        /// <summary>What to tell of, in the order it came.</summary>
        public OrderedDictionary<string, bool>? Unknown;
        /// <summary>What the passed over choices hold: the folder of the file, and anything else.</summary>
        public bool Folder, More;
    }

    private readonly Stack<Content> _open = new();
    // The strings come from the name table of the reader, so the reference is enough and a long one is not hashed again.
    private readonly HashSet<string> _told = new(ReferenceEqualityComparer.Instance);
    private Content? _passing;
    private int _skipBelow = -1;

    /// <summary>For the main part of a workbook, where the folder of the file alone is nothing to tell of.</summary>
    public bool IgnoresFolder { get; init; }

    /// <summary>How much deeper what is read stands for the alternatives around it: the AlternateContent and its choice.</summary>
    public int Added => _open.Count * 2;

    /// <summary>Whether this node belongs to an alternative that is not read, or is one of the marks around them.</summary>
    public bool Skips(XmlReader reader)
    {
        if (_skipBelow >= 0)
        {
            if (reader.Depth > _skipBelow)
            {
                if (IgnoresFolder && _passing is not null) Look(reader, _passing);
                return true;
            }
            // The end of the element that was left out.
            var left = reader.Depth == _skipBelow && reader.NodeType == XmlNodeType.EndElement;
            _skipBelow = -1;
            if (left) return true;
        }
        var start = reader.NodeType == XmlNodeType.Element;
        // The alternatives and nothing else but white space stand directly in an AlternateContent; anywhere else programs
        // could differ in what they read. Only what is read is checked.
        var directly = _open.TryPeek(out var around) && reader.Depth == around.Depth + 1;
        if (start && directly != (reader.NamespaceURI == Space && reader.LocalName is "Choice" or "Fallback")
            || directly && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
            throw RefusedException.Damaged;
        // The white space there is no part of a text around.
        if (directly && reader.NodeType is XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace) return true;
        if (reader.NamespaceURI != Space) return false;
        // Another element of this namespace could mean that something else is to be read.
        if (reader.LocalName is not ("AlternateContent" or "Choice" or "Fallback")) throw RefusedException.Damaged;
        switch (reader.LocalName)
        {
            case "AlternateContent" when start && !reader.IsEmptyElement: _open.Push(new() { Depth = reader.Depth }); break;
            case "AlternateContent" when !start:
                if (!_open.TryPop(out var done) || done.Unknown is null) break;
                // Left out, it does not count as told: the same namespace elsewhere is told of. Excel requires the one
                // namespace x15 for it; any other one, or another beside it, is told of, whatever its choice holds.
                if (IgnoresFolder && !done.Taken && done.Folder && !done.More && done.Unknown.Count == 1 && done.Unknown.GetAt(0).Key == ForFolder) break;
                foreach (var space in done.Unknown.Keys)
                    if (_told.Add(space)) unread(space);
                break;
            case "Choice" or "Fallback" when start:
                var content = _open.Peek();
                var fallback = reader.LocalName == "Fallback";
                // Behind the fallback, programs could differ in which of the two they take.
                if (content.Fallback) throw RefusedException.Damaged;
                content.Fallback |= fallback;
                var read = !content.Taken && (fallback || Known(reader));
                var unknown = !read && !content.Taken && !fallback;
                if (unknown) Note(reader, content.Unknown ??= new(ReferenceEqualityComparer.Instance));
                content.Taken |= read;
                if (!read && !reader.IsEmptyElement) (_skipBelow, _passing) = (reader.Depth, unknown ? content : null);
                break;
        }
        return true;
    }

    private static string[] Required(XmlReader reader)
    {
        var value = reader.GetAttribute("Requires").AsSpan();
        // One more than allowed: the last range then holds all the rest, and no string is made of it.
        Span<Range> found = stackalloc Range[MostRequired + 1];
        var count = value.Split(found, ' ', StringSplitOptions.RemoveEmptyEntries);
        if (count > MostRequired) throw RefusedException.Damaged;
        var names = new string[count];
        for (var i = 0; i < count; i++) names[i] = value[found[i]].ToString();
        return names;
    }

    private bool Known(XmlReader reader) =>
        Required(reader) is { Length: > 0 } names && names.All(n => reader.LookupNamespace(n) is { } space && known.Contains(space));

    /// <summary>The namespaces of a choice that are not known; a prefix that is not declared stands for itself.</summary>
    private void Note(XmlReader reader, OrderedDictionary<string, bool> unknown)
    {
        var names = Required(reader);
        if (names.Length == 0) unknown.TryAdd(string.Empty, true);
        foreach (var name in names)
        {
            var space = reader.LookupNamespace(name);
            if (space is null) unknown.TryAdd(reader.NameTable.Add(name), true);
            else if (!known.Contains(space)) unknown.TryAdd(space, true);
        }
    }

    private static void Look(XmlReader reader, Content content)
    {
        if (reader.NodeType is XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace) return;
        if (reader.NodeType == XmlNodeType.Element && reader.IsEmptyElement && reader.Is("absPath", Folder) && OnlyUrl(reader)) content.Folder = true;
        else content.More = true;
    }

    /// <summary>Whether an element has no attribute besides <c>url</c> and declarations of namespaces.</summary>
    private static bool OnlyUrl(XmlReader reader)
    {
        var only = true;
        while (only && reader.MoveToNextAttribute())
            only = reader.NamespaceURI == "http://www.w3.org/2000/xmlns/" || (reader.NamespaceURI.Length == 0 && reader.LocalName == "url");
        reader.MoveToElement();
        return only;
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

    /// <summary>Everything that one file with links names.</summary>
    public static IEnumerable<(string Kind, string Target, bool Outside)> AllOf(Package package, string file, Limits limits)
    {
        var cut = file.LastIndexOf("_rels/", StringComparison.OrdinalIgnoreCase);
        return In(package, file, cut < 0 ? "" : file[..cut], limits)._byId.Values;
    }

    private static Links In(Package package, string file, string folder, Limits limits)
    {
        const string space = "http://schemas.openxmlformats.org/package/2006/relationships";
        var links = new Links();
        Xml.Read(package, file, limits, root => root.Is("Relationships", space), reader =>
        {
            if (reader.NodeType != XmlNodeType.Element || !reader.Is("Relationship", space)) return;
            if (reader.GetAttribute("Id") is not { } id || reader.GetAttribute("Target") is not { } target || reader.GetAttribute("Type") is not { } kind)
                throw RefusedException.Damaged;
            // The strict form has other names for the same kinds. Nothing else of it is understood.
            if (kind.StartsWith("http://purl.oclc.org/ooxml/", StringComparison.Ordinal)) throw new RefusedException(Refusal.Unknown);
            var outside = reader.GetAttribute("TargetMode") == "External";
            Limits.Keep(links._byId.Count);
            // Two links with one id could be read in two ways.
            if (!links._byId.TryAdd(id, (KindOf(kind), outside ? target : Find(package, folder, target), outside))) throw RefusedException.Damaged;
        });
        return links;
    }

    /// <summary>
    /// The last step of a known type. Any other type stays whole, so that it cannot pass for a known kind by its end.
    /// </summary>
    private static string KindOf(string type) =>
        type.StartsWith(Xml.Office + "/", StringComparison.Ordinal)
        || type.StartsWith("http://schemas.openxmlformats.org/package/2006/relationships/", StringComparison.Ordinal)
        || type.StartsWith("http://schemas.microsoft.com/office/", StringComparison.Ordinal)
            ? type[(type.LastIndexOf('/') + 1)..]
            : type;

    /// <summary>The part a target names, as it stands or with its percent signs decoded.</summary>
    private static string Find(Package package, string folder, string target)
    {
        var name = Resolve(folder, target);
        if (Decoded(target) is not { } decoded) return name;
        var other = Resolve(folder, decoded);
        if (string.Equals(name, other, StringComparison.OrdinalIgnoreCase) || !package.Has(other)) return name;
        // With both there, programs could differ in which they take.
        return package.Has(name) ? throw RefusedException.Damaged : other;
    }

    /// <summary>
    /// Null when there is nothing to decode, or when decoding is not safe: broken signs, no UTF-8, or a step that would
    /// turn into more than a name.
    /// </summary>
    private static string? Decoded(string target)
    {
        if (!target.Contains('%')) return null;
        var strict = new System.Text.UTF8Encoding(false, true);
        var steps = target.Split('/');
        for (var i = 0; i < steps.Length; i++)
        {
            if (!steps[i].Contains('%')) continue;
            var pieces = steps[i].Split('%');
            var bytes = new List<byte>(System.Text.Encoding.UTF8.GetBytes(pieces[0]));
            foreach (var piece in pieces.Skip(1))
            {
                if (piece.Length < 2 || !byte.TryParse(piece.AsSpan(0, 2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var one)) return null;
                bytes.Add(one);
                bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(piece[2..]));
            }
            try { steps[i] = strict.GetString(bytes.ToArray()); }
            catch (System.Text.DecoderFallbackException) { return null; }
            if (steps[i] is "." or ".." || steps[i].Any(c => c is '/' or '\\' || char.IsControl(c))) return null;
        }
        return string.Join('/', steps);
    }

    public string? Target(string? id) => id is not null && _byId.TryGetValue(id, out var link) ? link.Target : null;

    /// <summary>Whether the link with this id names a part that is there.</summary>
    public bool Reaches(Package package, string id) => _byId.TryGetValue(id, out var link) && !link.Outside && package.Has(link.Target);

    /// <summary>The parts of one kind, in the order of the file. One that is not there would be content lost without a word.</summary>
    public IEnumerable<(string Id, string Part)> Inside(Package package, string kind) =>
        _byId.Where(l => l.Value.Kind == kind && !l.Value.Outside)
            .Select(l => package.Has(l.Value.Target) ? (l.Key, l.Value.Target) : throw RefusedException.Damaged);

    /// <summary>
    /// The part of a kind of which a document has one at most, or null. With two, programs could differ in which they
    /// take; several links to one part are one.
    /// </summary>
    public string? Only(Package package, string kind) =>
        Inside(package, kind).Select(l => l.Part).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray() switch
        {
            [] => null,
            [var one] => one,
            _ => throw RefusedException.Damaged,
        };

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
