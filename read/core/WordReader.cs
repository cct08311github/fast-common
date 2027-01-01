using System.Xml;

namespace Fast.Read;

/// <summary>The text of a docx: the body, then headers, footers, notes and comments.</summary>
internal sealed class WordReader(Package package, Limits limits, Answer answer)
{
    internal const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private readonly Styles _styles = new();

    // Word always writes the last one for a picture that is placed by percent, and a choice of it holds numbers alone;
    // without it, ordinary documents would be noted as having a form that is not known.
    private Alternatives Forms() => new(text => answer.Note(NoteKind.UnknownForm, text),
        "http://schemas.microsoft.com/office/word/2010/wordprocessingShape",
        "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup",
        "http://schemas.microsoft.com/office/word/2010/wordprocessingCanvas",
        "http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing");

    public void Read(string main)
    {
        var links = Links.Of(package, main, limits);
        if (links.Only(package, "styles") is { } styles) ReadStyles(styles);
        Story(SectionKind.Body, main, "document");
        foreach (var (kind, section, element) in ((string, SectionKind, string)[])
            [("header", SectionKind.Header, "hdr"), ("footer", SectionKind.Footer, "ftr"), ("footnotes", SectionKind.Footnotes, "footnotes"),
                ("endnotes", SectionKind.Endnotes, "endnotes"), ("comments", SectionKind.Comments, "comments")])
        {
            // Several links can lead to one part, which is one header or footer then.
            foreach (var part in links.Inside(package, kind).Select(l => l.Part).Distinct(StringComparer.OrdinalIgnoreCase)) Story(section, part, element);
        }
    }

    /// <param name="Type">
    /// A style is one only for what is of its type, and is based only on one of it. Null, when the file does not say,
    /// stands for either.
    /// </param>
    private readonly record struct Said(string? Type, byte? Level, bool? Hidden, string? Base);

    private void ReadStyles(string part)
    {
        // Styles of two types may have the same id.
        var styles = new Dictionary<(string? Type, string Id), Said>();
        // The styles that are used where none is named, by their type.
        var defaults = new Dictionary<string, Said>();
        var inDefaults = false;
        string? id = null, basedOn = null;
        string? type = null;
        var (isDefault, count) = (false, 0);
        byte? level = null;
        bool? hidden = null;
        // What a table style says for a part of the table, such as its first row, is not said for the whole style.
        var inPart = false;
        var forms = Forms();
        var former = new Former();

        // Without an id, or with an empty one, a style is not one that can be named.
        void Keep()
        {
            Limits.Keep(count++);
            var said = new Said(type, level, hidden, basedOn);
            var kind = type ?? "paragraph";
            if (isDefault && !defaults.TryAdd(kind, said) && defaults[kind] with { Type = null } != said with { Type = null }) throw RefusedException.Damaged;
            if (id is not { Length: > 0 }) return;
            // With two of one type and id that say different things, programs could differ in which they take.
            if (!styles.TryAdd((type, id), said) && styles[(type, id)] != said) throw RefusedException.Damaged;
        }

        Xml.Read(package, part, limits, root => root.Is("styles", W), reader =>
        {
            if (forms.Skips(reader) || former.Skips(reader) || reader.NamespaceURI != W) return;
            if (reader.LocalName == "tblStylePr") inPart = reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement;
            else if (inPart) return;
            else if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "style")
                {
                    (id, basedOn, level, hidden) = (reader.GetAttribute("styleId", W), null, null, null);
                    (type, isDefault) = (reader.GetAttribute("type", W), Xml.IsTrue(reader.GetAttribute("default", W)));
                    if (reader.IsEmptyElement) Keep();
                }
                else if (reader.LocalName == "rPrDefault") inDefaults = !reader.IsEmptyElement;
                else if (inDefaults)
                {
                    if (reader.LocalName == "vanish") _styles.Hidden = reader.IsOn(W);
                }
                else if (reader.LocalName == "basedOn") basedOn = reader.GetAttribute("val", W);
                else if (reader.LocalName == "outlineLvl") level = Level(reader);
                else if (reader.LocalName == "vanish") hidden = reader.IsOn(W);
            }
            else if (reader is { NodeType: XmlNodeType.EndElement, LocalName: "style" }) Keep();
            else if (reader is { NodeType: XmlNodeType.EndElement, LocalName: "rPrDefault" }) inDefaults = false;
        });

        var resolved = Resolve(styles);
        // Those without a type first: one that says its type comes before them.
        foreach (var ((kind, name), _) in styles.OrderBy(s => s.Key.Type is not null))
        {
            var all = resolved[(kind, name)];
            var style = new Style(all.Level ?? 0, all.Hidden ?? false);
            if (kind is null or "paragraph") _styles.Paragraphs[name] = style;
            if (kind is null or "character") _styles.Characters[name] = style;
        }

        Style Default(Said own)
        {
            var more = BaseOf(styles, own) is { } from ? resolved[from] : default;
            return new(own.Level ?? more.Level ?? 0, own.Hidden ?? more.Hidden ?? false);
        }

        if (defaults.TryGetValue("paragraph", out var paragraph)) _styles.Paragraph = Default(paragraph);
        if (defaults.TryGetValue("character", out var character)) _styles.Character = Default(character);
    }

    /// <summary>
    /// The style that one is based on: of its type, or else one without a type. For one without a type, which stands for
    /// either, a paragraph style comes before a character style.
    /// </summary>
    private static (string? Type, string Id)? BaseOf(Dictionary<(string? Type, string Id), Said> styles, Said own)
    {
        if (own.Base is not { } id) return null;
        foreach (var type in own.Type is null ? (ReadOnlySpan<string?>)[null, "paragraph", "character"] : [own.Type, null])
            if (styles.ContainsKey((type, id))) return (type, id);
        return null;
    }

    /// <summary>
    /// What a style leaves open comes from the one it is based on, and so on until that would come round again. Without
    /// recursion and each style once: a chain can be as long as there are styles.
    /// </summary>
    private static Dictionary<(string? Type, string Id), (byte? Level, bool? Hidden)> Resolve(Dictionary<(string? Type, string Id), Said> styles)
    {
        var resolved = new Dictionary<(string? Type, string Id), (byte? Level, bool? Hidden)>();
        var chain = new List<((string? Type, string Id) Key, Said Own)>();
        var places = new Dictionary<(string? Type, string Id), int>();
        foreach (var start in styles.Keys)
        {
            // One by one: clearing a map costs as much as its largest size, for each of a million styles after a long chain.
            foreach (var (key, _) in chain) places.Remove(key);
            chain.Clear();
            (byte? Level, bool? Hidden) more = default;
            var circle = -1;
            for (var id = start; ;)
            {
                if (resolved.TryGetValue(id, out more)) break;
                if (places.TryGetValue(id, out circle)) break;
                circle = -1;
                var own = styles[id];
                places[id] = chain.Count;
                chain.Add((id, own));
                if (BaseOf(styles, own) is not { } from) break;
                id = from;
            }
            var end = chain.Count;
            if (circle >= 0)
            {
                // Each in a circle takes from those after it, up to itself: twice round from the back gives all of them.
                var length = end - circle;
                for (var i = 2 * length - 1; i >= 0; i--)
                {
                    var (key, own) = chain[circle + i % length];
                    more = (own.Level ?? more.Level, own.Hidden ?? more.Hidden);
                    if (i < length) resolved[key] = more;
                }
                (end, more) = (circle, resolved[chain[circle].Key]);
            }
            for (var i = end - 1; i >= 0; i--)
            {
                more = (chain[i].Own.Level ?? more.Level, chain[i].Own.Hidden ?? more.Hidden);
                resolved[chain[i].Key] = more;
            }
        }
        return resolved;
    }

    /// <summary>In the file 0 is the first heading and 9 is body text.</summary>
    private static byte Level(XmlReader reader) => Xml.Number(reader.GetAttribute("val", W), 9) is >= 0 and < 9 and var level ? (byte)(level + 1) : (byte)0;

    /// <summary>One part with paragraphs and tables.</summary>
    private void Story(SectionKind kind, string part, string element)
    {
        answer.Section(kind, part);
        var links = Links.Of(package, part, limits);
        var forms = Forms();
        var story = new Story(answer, _styles, links, kind, part);
        Xml.Read(package, part, limits, root => root.Is(element, W), reader =>
        {
            if (forms.Skips(reader)) return;
            // As in a sheet: what follows an element inside of a text would be lost.
            if (story.InText && reader.NodeType == XmlNodeType.Element) throw RefusedException.Damaged;
            story.Take(reader);
        });
        story.Finish();
    }

    internal static byte LevelOf(XmlReader reader) => Level(reader);
}

/// <param name="Level">Of a heading, or 0.</param>
internal readonly record struct Style(byte Level, bool Hidden);

internal sealed class Styles
{
    public readonly Dictionary<string, Style> Paragraphs = [], Characters = [];
    /// <summary>Those used where none is named, or one that is not there.</summary>
    public Style Paragraph, Character;
    /// <summary>What the document says for all text.</summary>
    public bool Hidden;

    public Style OfParagraph(string? id) => Paragraphs.TryGetValue(id ?? "", out var style) ? style : Paragraph;

    public Style OfCharacter(string? id) => Characters.TryGetValue(id ?? "", out var style) ? style : Character;

    /// <summary>
    /// What is said for all text holds whatever the styles say (ISO 29500-1, 17.7.3); otherwise a style of characters
    /// turns around what the style of the paragraph says.
    /// </summary>
    public bool Hides(bool paragraph, bool character) => Hidden || paragraph != character;
}

/// <summary>What the properties were before a tracked change, which is not what they are.</summary>
internal sealed class Former
{
    private int _below = -1;

    /// <summary>Whether the node stands inside such a record.</summary>
    public bool Skips(XmlReader reader)
    {
        if (_below >= 0)
        {
            if (reader.Depth > _below) return true;
            _below = -1;
        }
        if (reader is { NodeType: XmlNodeType.Element, IsEmptyElement: false, NamespaceURI: WordReader.W } && reader.LocalName.EndsWith("PrChange", StringComparison.Ordinal))
            _below = reader.Depth;
        return false;
    }
}

/// <summary>The paragraphs of one part. Text boxes stand inside a paragraph and come after it.</summary>
internal sealed class Story(Answer answer, Styles styles, Links links, SectionKind kind, string part)
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private sealed class Box
    {
        public readonly Runs Paragraph = new();
        public readonly List<(List<Run> Runs, byte Level, byte Depth)> Done = [];
        public readonly Stack<Table> Tables = new();
        public int ParagraphAt = -1;
        public byte Level, ListDepth;
        public bool HiddenByStyle, Hidden;
        public string? LinkTarget;
        public bool PropertiesOfMark;
        /// <summary>What <see cref="Done"/> and the box itself count in what is held back.</summary>
        public long Held;
        /// <summary>Whether the box stands in hidden text or a hidden row of a table, which hides all that is in it.</summary>
        public bool InHidden;
    }

    private sealed class Table
    {
        public List<List<Run>> Cells = [];
        public List<Run> Cell = [];
        public bool First = true;
        /// <summary>Whether the cell has had a paragraph or a row of a table in it, also an empty one.</summary>
        public bool Lines;
        /// <summary>
        /// Rows belong to the table, cells to a row, text and tables to a cell. Elsewhere they would be lost, or added to
        /// a cell that is already done, and to a table around it more than once.
        /// </summary>
        public bool InRow, InCell;
        /// <summary>What the row takes when written.</summary>
        public long Held;
        /// <summary>Whether the row is hidden, and whether something around the table is, which hides all of its rows.</summary>
        public bool Hidden, HiddenAround;
    }

    private readonly Stack<Box> _outer = new();
    private readonly Stack<RunMarks> _changes = new();
    private Box _box = new();
    private string? _textKind;
    private readonly Former _former = new();
    /// <summary>The elements of this part whose content is not read, each told of once.</summary>
    private readonly HashSet<string> _unread = [];
    /// <summary>What all that is not written yet takes, at least: it is in memory until then.</summary>
    private long _held;

    private void Hold(Box box, long more)
    {
        box.Held += more;
        if ((_held += more) > AnswerLimits.ToShow.Bytes) throw new ReachedException(Reached.Answer);
    }

    private void Hold(Table row, long more)
    {
        row.Held += more;
        // A row is one block.
        if ((_held += more) > AnswerLimits.ToShow.Bytes || row.Held > Answer.Longest) throw new ReachedException(Reached.Answer);
    }

    private void Release(Table row)
    {
        _held -= row.Held;
        row.Held = 0;
    }

    /// <summary>A paragraph that waits to be written.</summary>
    private void Wait(List<Run> runs, byte level, byte depth)
    {
        Hold(_box, 32 + Runs.Size(runs));
        _box.Done.Add((runs, level, depth));
    }

    public void Take(XmlReader reader)
    {
        if (_former.Skips(reader)) return;
        switch (reader.NodeType)
        {
            case XmlNodeType.Element when Name(reader) is { } name:
                var empty = reader.IsEmptyElement;
                Start(reader, name);
                if (empty) End(name);
                break;
            case XmlNodeType.EndElement when Name(reader) is { } ending:
                End(ending);
                break;
            case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA when _textKind is not null:
                Add(reader.Value, _textKind is "instrText" or "delInstrText" ? RunMarks.FieldCode : RunMarks.None);
                break;
        }
    }

    public bool InText => _textKind is not null;

    /// <summary>A text box that no paragraph follows would be lost.</summary>
    public void Finish() => WriteBoxes();

    /// <summary>An equation outside a paragraph is itself a paragraph. Inside one, including an oMathPara,
    /// only its characters are read. Only the element that opened the paragraph may close it.</summary>
    private string? Name(XmlReader reader) => reader.NamespaceURI switch
    {
        W => reader.LocalName,
        Xml.Math when reader.LocalName is "r" or "t" => reader.LocalName,
        Xml.Math when reader.LocalName is "oMathPara" or "oMath" && (_box.ParagraphAt < 0 || _box.ParagraphAt == reader.Depth) => "p",
        _ => null,
    };

    private RunMarks Changed => _changes.Count > 0 ? _changes.Peek() : RunMarks.None;

    private bool InHidden => _box.Tables.TryPeek(out var table) ? table.Hidden : _box.InHidden;

    private void Add(string text, RunMarks marks = RunMarks.None) =>
        _box.Paragraph.Add(text, marks | Changed | (_box.Hidden || InHidden ? RunMarks.Hidden : 0));

    private void Start(XmlReader reader, string name)
    {
        switch (name)
        {
            case "p":
                _box.ParagraphAt = reader.Depth;
                (_box.Level, _box.ListDepth, _box.HiddenByStyle) = (styles.Paragraph.Level, 0, styles.Paragraph.Hidden);
                break;
            case "pStyle": (_box.Level, _box.HiddenByStyle) = styles.OfParagraph(reader.GetAttribute("val", W)); break;
            case "outlineLvl": _box.Level = WordReader.LevelOf(reader); break;
            case "ilvl": _box.ListDepth = (byte)(Math.Clamp(Xml.Number(reader.GetAttribute("val", W)), 0, 8) + 1); break;
            case "numId": if (reader.GetAttribute("val", W) == "0") _box.ListDepth = 0; else if (_box.ListDepth == 0) _box.ListDepth = 1; break;
            case "pPr": _box.PropertiesOfMark = true; break;
            case "r": _box.Hidden = styles.Hides(_box.HiddenByStyle, styles.Character.Hidden); break;
            // Inside the properties of a paragraph these are about its mark, not about its text. What stands at the text
            // itself comes after the styles and decides.
            case "rStyle" when !_box.PropertiesOfMark: _box.Hidden = styles.Hides(_box.HiddenByStyle, styles.OfCharacter(reader.GetAttribute("val", W)).Hidden); break;
            case "vanish" when !_box.PropertiesOfMark: _box.Hidden = reader.IsOn(W); break;
            case "t" or "delText" or "instrText" or "delInstrText": _textKind = name; break;
            case "tab" or "ptab": if (!_box.PropertiesOfMark) Add("\t"); break;
            case "br" or "cr": Add("\n"); break;
            case "noBreakHyphen": Add("\u2011"); break;
            case "softHyphen": Add("\u00AD"); break;
            case "sym": Add($"[{reader.GetAttribute("font", W)} {reader.GetAttribute("char", W)}]"); break;
            case "footnoteReference" or "endnoteReference" or "commentReference": Add(reader.GetAttribute("id", W) ?? "", RunMarks.Reference); break;
            case "footnote" or "endnote" or "comment": Wait([new(RunMarks.Reference, reader.GetAttribute("id", W) ?? "")], 0, 0); break;
            case "fldSimple": Add(reader.GetAttribute("instr", W) ?? "", RunMarks.FieldCode); break;
            case "hyperlink": _box.LinkTarget = links.Target(reader.GetAttribute("id", Xml.Office)) + (reader.GetAttribute("anchor", W) is { } anchor ? "#" + anchor : ""); break;
            case "ins" or "moveTo": _changes.Push(Changed | RunMarks.Inserted); break;
            case "del" or "moveFrom": _changes.Push(Changed | RunMarks.Deleted); break;
            // Other documents, whose content would be shown in this place.
            case "altChunk" or "subDoc": if (_unread.Add(name)) answer.Note(NoteKind.UnknownForm, name); break;
            case "tbl":
                if (_box.Tables.TryPeek(out var around) && !around.InCell) throw RefusedException.Damaged;
                _box.Tables.Push(new() { HiddenAround = InHidden });
                break;
            case "tr":
                if (!_box.Tables.TryPeek(out var row)) break;
                if (row.InRow) throw RefusedException.Damaged;
                Release(row);
                (row.Cells, row.Hidden, row.InRow) = ([], row.HiddenAround, true);
                break;
            // In the properties of a row.
            case "hidden": if (_box.Tables.TryPeek(out var hidden)) hidden.Hidden |= reader.IsOn(W); break;
            case "tc":
                if (!_box.Tables.TryPeek(out var cell)) break;
                if (!cell.InRow || cell.InCell) throw RefusedException.Damaged;
                (cell.Cell, cell.Lines, cell.InCell) = ([], false, true);
                break;
            case "txbxContent":
                var hiding = _box.Hidden || InHidden;
                _outer.Push(_box);
                _box = new() { InHidden = hiding };
                Hold(_box, 256);
                break;
        }
    }

    private void End(string name)
    {
        switch (name)
        {
            case "p":
                _box.ParagraphAt = -1;
                Close(_box.Paragraph.Take(), _box.Level, _box.ListDepth);
                break;
            case "pPr": _box.PropertiesOfMark = false; break;
            case "r": _box.Hidden = false; break;
            case "t" or "delText" or "instrText" or "delInstrText": _textKind = null; break;
            case "hyperlink":
                if (!string.IsNullOrEmpty(_box.LinkTarget)) Add(_box.LinkTarget, RunMarks.LinkTarget);
                _box.LinkTarget = null;
                break;
            case "ins" or "moveTo" or "del" or "moveFrom": _ = _changes.TryPop(out _); break;
            case "tc":
                if (!_box.Tables.TryPeek(out var cell)) break;
                if (cell.Cells.Count >= AnswerLimits.Columns) throw new ReachedException(Reached.Cells);
                Hold(cell, 4);
                cell.Cells.Add(cell.Cell);
                cell.InCell = false;
                break;
            case "tr":
                if (!_box.Tables.TryPeek(out var table)) break;
                EndRow(table);
                table.InRow = false;
                break;
            case "footnote" or "endnote" or "comment":
                // One without content has no paragraph that would take its number along.
                if (_outer.Count == 0 && _box.Tables.Count == 0) WriteDone(_box);
                break;
            case "tbl":
                if (_box.Tables.TryPop(out var closed)) Release(closed);
                WriteBoxes();
                break;
            case "txbxContent" when _outer.Count > 0:
                var inner = _box;
                _box = _outer.Pop();
                _boxes.Add(inner);
                break;
        }
    }

    private readonly List<Box> _boxes = [];

    /// <summary>A paragraph is complete. In a table it goes into the cell, otherwise it is written.</summary>
    private void Close(List<Run> runs, byte level, byte depth)
    {
        if (_box.Tables.TryPeek(out var table))
        {
            if (!table.InCell) throw RefusedException.Damaged;
            if (table.Lines) table.Cell.Add(new(RunMarks.None, "\n"));
            table.Cell.AddRange(runs);
            table.Lines = true;
            Hold(table, 7 + Runs.Size(runs));
        }
        else if (_outer.Count > 0) Wait(runs, level, depth);
        else
        {
            WriteDone(_box);
            answer.Paragraph(runs, level, depth);
        }
        WriteBoxes();
    }

    private void EndRow(Table table)
    {
        if (_box.Tables.Count > 1)
        {
            // A table in a cell of another one: its rows become lines of that cell, parted by tabs.
            _box.Tables.Pop();
            var outer = _box.Tables.Peek();
            if (outer.Lines) outer.Cell.Add(new(RunMarks.None, "\n"));
            outer.Lines = true;
            // What was held for the inner row is now held for the outer one, with what parts its cells.
            // A row without cells is a line too.
            var moved = table.Held + 7L * Math.Max(1, table.Cells.Count);
            Release(table);
            Hold(outer, moved);
            for (var i = 0; i < table.Cells.Count; i++)
            {
                if (i > 0) outer.Cell.Add(new(RunMarks.None, "\t"));
                outer.Cell.AddRange(table.Cells[i]);
            }
            _box.Tables.Push(table);
        }
        else if (_outer.Count > 0)
        {
            var line = new List<Run>();
            for (var i = 0; i < table.Cells.Count; i++)
            {
                if (i > 0) line.Add(new(RunMarks.None, "\t"));
                line.AddRange(table.Cells[i]);
            }
            Release(table);
            Wait(line, 0, 0);
        }
        else
        {
            WriteDone(_box);
            answer.TableRow(table.Cells, table.First);
            Release(table);
        }
        table.First = false;
        WriteBoxes();
    }

    private void WriteDone(Box box)
    {
        foreach (var (runs, level, depth) in box.Done) answer.Paragraph(runs, level, depth);
        box.Done.Clear();
        _held -= box.Held;
        box.Held = 0;
    }

    /// <summary>Text boxes come once nothing around them is open any more.</summary>
    private void WriteBoxes()
    {
        if (_outer.Count > 0 || _box.Tables.Count > 0 || _boxes.Count == 0) return;
        answer.Section(SectionKind.TextBox, "");
        foreach (var box in _boxes) WriteDone(box);
        _boxes.Clear();
        answer.Section(kind, part);
    }
}
