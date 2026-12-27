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
            foreach (var (_, part) in links.Inside(package, kind)) Story(section, part, element);
        }
    }

    private void ReadStyles(string part)
    {
        var styles = new Dictionary<string, (byte? Level, bool? Hidden, string? Base)>();
        // The styles that are used where none is named, by their type.
        var defaults = new Dictionary<string, (byte? Level, bool? Hidden, string? Base)>();
        var inDefaults = false;
        string? id = null, basedOn = null, type = null;
        byte? level = null;
        bool? hidden = null;
        // What a table style says for a part of the table, such as its first row, is not said for the whole style.
        var inPart = false;
        var forms = Forms();
        var former = new Former();

        // Without an id, or with an empty one, a style is not one that can be named.
        void Keep()
        {
            var said = (level, hidden, basedOn);
            if (type is not null && !defaults.TryAdd(type, said) && defaults[type] != said) throw RefusedException.Damaged;
            if (id is not { Length: > 0 }) return;
            // With two of one id that say different things, programs could differ in which they take.
            if (!styles.TryAdd(id, said) && styles[id] != said) throw RefusedException.Damaged;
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
                    type = Xml.IsTrue(reader.GetAttribute("default", W)) ? reader.GetAttribute("type", W) ?? "paragraph" : null;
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
        // What a style leaves open comes from the one it is based on, and so on; a circle ends after some steps.
        Style Resolve((byte? Level, bool? Hidden, string? Base) all)
        {
            for (var steps = 0; steps < 10 && (all.Level is null || all.Hidden is null) && all.Base is { } from && styles.TryGetValue(from, out var more); steps++)
                all = (all.Level ?? more.Level, all.Hidden ?? more.Hidden, more.Base);
            return new(all.Level ?? 0, all.Hidden ?? false);
        }

        foreach (var (name, own) in styles) _styles.ById[name] = Resolve(own);
        if (defaults.TryGetValue("paragraph", out var paragraph)) _styles.Paragraph = Resolve(paragraph);
        if (defaults.TryGetValue("character", out var character)) _styles.Character = Resolve(character);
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
            if (!forms.Skips(reader)) story.Take(reader);
        });
    }

    internal static byte LevelOf(XmlReader reader) => Level(reader);
}

/// <param name="Level">Of a heading, or 0.</param>
internal readonly record struct Style(byte Level, bool Hidden);

internal sealed class Styles
{
    public readonly Dictionary<string, Style> ById = [];
    /// <summary>Those used where none is named, or one that is not there.</summary>
    public Style Paragraph, Character;
    /// <summary>What the document says for all text.</summary>
    public bool Hidden;

    public Style OfParagraph(string? id) => ById.TryGetValue(id ?? "", out var style) ? style : Paragraph;

    public Style OfCharacter(string? id) => ById.TryGetValue(id ?? "", out var style) ? style : Character;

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
        public byte Level, ListDepth;
        public bool HiddenByStyle, Hidden;
        public string? LinkTarget;
        public bool PropertiesOfMark;
    }

    private sealed class Table
    {
        public List<List<Run>> Cells = [];
        public List<Run> Cell = [];
        public bool First = true;
    }

    private readonly Stack<Box> _outer = new();
    private readonly Stack<RunMarks> _changes = new();
    private Box _box = new();
    private string? _textKind;
    private readonly Former _former = new();

    public void Take(XmlReader reader)
    {
        if (_former.Skips(reader)) return;
        switch (reader.NodeType)
        {
            case XmlNodeType.Element when IsKnown(reader):
                var empty = reader.IsEmptyElement;
                var name = reader.LocalName;
                Start(reader, name);
                if (empty) End(name);
                break;
            case XmlNodeType.EndElement when IsKnown(reader):
                End(reader.LocalName);
                break;
            case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA when _textKind is not null:
                Add(reader.Value, _textKind is "instrText" or "delInstrText" ? RunMarks.FieldCode : RunMarks.None);
                break;
        }
    }

    /// <summary>Of an equation only the characters are read, not how they stand.</summary>
    private static bool IsKnown(XmlReader reader) => reader.NamespaceURI == W || (reader.NamespaceURI == Xml.Math && reader.LocalName is "r" or "t");

    private RunMarks Changed => _changes.Count > 0 ? _changes.Peek() : RunMarks.None;

    private void Add(string text, RunMarks marks = RunMarks.None) => _box.Paragraph.Add(text, marks | Changed | (_box.Hidden ? RunMarks.Hidden : 0));

    private void Start(XmlReader reader, string name)
    {
        switch (name)
        {
            case "p":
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
            case "webHidden" when !_box.PropertiesOfMark: _box.Hidden |= reader.IsOn(W); break;
            case "t" or "delText" or "instrText" or "delInstrText": _textKind = name; break;
            case "tab" or "ptab": if (!_box.PropertiesOfMark) Add("\t"); break;
            case "br" or "cr": Add("\n"); break;
            case "noBreakHyphen": Add("\u2011"); break;
            case "softHyphen": Add("\u00AD"); break;
            case "sym": Add($"[{reader.GetAttribute("font", W)} {reader.GetAttribute("char", W)}]"); break;
            case "footnoteReference" or "endnoteReference" or "commentReference": Add(reader.GetAttribute("id", W) ?? "", RunMarks.Reference); break;
            case "footnote" or "endnote" or "comment": _box.Done.Add(([new(RunMarks.Reference, reader.GetAttribute("id", W) ?? "")], 0, 0)); break;
            case "fldSimple": Add(reader.GetAttribute("instr", W) ?? "", RunMarks.FieldCode); break;
            case "hyperlink": _box.LinkTarget = links.Target(reader.GetAttribute("id", Xml.Office)) + (reader.GetAttribute("anchor", W) is { } anchor ? "#" + anchor : ""); break;
            case "ins" or "moveTo": _changes.Push(Changed | RunMarks.Inserted); break;
            case "del" or "moveFrom": _changes.Push(Changed | RunMarks.Deleted); break;
            case "tbl": _box.Tables.Push(new()); break;
            case "tr": _box.Tables.TryPeek(out var row); if (row is not null) row.Cells = []; break;
            case "tc": _box.Tables.TryPeek(out var cell); if (cell is not null) cell.Cell = []; break;
            case "txbxContent":
                _outer.Push(_box);
                _box = new();
                break;
        }
    }

    private void End(string name)
    {
        switch (name)
        {
            case "p": Close(_box.Paragraph.Take(), _box.Level, _box.ListDepth); break;
            case "pPr": _box.PropertiesOfMark = false; break;
            case "r": _box.Hidden = false; break;
            case "t" or "delText" or "instrText" or "delInstrText": _textKind = null; break;
            case "hyperlink":
                if (!string.IsNullOrEmpty(_box.LinkTarget)) Add(_box.LinkTarget, RunMarks.LinkTarget);
                _box.LinkTarget = null;
                break;
            case "ins" or "moveTo" or "del" or "moveFrom": _ = _changes.TryPop(out _); break;
            case "tc":
                if (_box.Tables.TryPeek(out var cell)) cell.Cells.Add(cell.Cell);
                break;
            case "tr":
                if (!_box.Tables.TryPeek(out var table)) break;
                EndRow(table);
                break;
            case "tbl":
                _ = _box.Tables.TryPop(out _);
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
            if (table.Cell.Count > 0) table.Cell.Add(new(RunMarks.None, "\n"));
            table.Cell.AddRange(runs);
        }
        else if (_outer.Count > 0) _box.Done.Add((runs, level, depth));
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
            if (outer.Cell.Count > 0) outer.Cell.Add(new(RunMarks.None, "\n"));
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
            foreach (var cell in table.Cells)
            {
                if (line.Count > 0) line.Add(new(RunMarks.None, "\t"));
                line.AddRange(cell);
            }
            _box.Done.Add((line, 0, 0));
        }
        else
        {
            WriteDone(_box);
            answer.TableRow(table.Cells, table.First);
        }
        table.First = false;
        WriteBoxes();
    }

    private void WriteDone(Box box)
    {
        foreach (var (runs, level, depth) in box.Done) answer.Paragraph(runs, level, depth);
        box.Done.Clear();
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
