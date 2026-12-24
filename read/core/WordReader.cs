using System.Xml;

namespace Fast.Read;

/// <summary>The text of a docx: the body, then headers, footers, notes and comments.</summary>
internal sealed class WordReader(Package package, Limits limits, Answer answer)
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Shapes = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";

    /// <summary>The level of headings by the id of the style.</summary>
    private readonly Dictionary<string, byte> _levels = [];

    public void Read(string main)
    {
        var links = Links.Of(package, main, limits);
        foreach (var (_, part) in links.Inside(package, "styles").Take(1)) ReadStyles(part);
        Story(SectionKind.Body, main);
        foreach (var (kind, section) in ((string, SectionKind)[])
            [("header", SectionKind.Header), ("footer", SectionKind.Footer), ("footnotes", SectionKind.Footnotes), ("endnotes", SectionKind.Endnotes), ("comments", SectionKind.Comments)])
        {
            foreach (var (_, part) in links.Inside(package, kind)) Story(section, part);
        }
    }

    private void ReadStyles(string part)
    {
        var levels = new Dictionary<string, (byte? Level, string? Base)>();
        string? id = null, basedOn = null;
        byte? level = null;
        Xml.Read(package, part, limits, reader =>
        {
            if (reader.NamespaceURI != W) return;
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "style") (id, basedOn, level) = (reader.GetAttribute("styleId", W), null, null);
                else if (reader.LocalName == "basedOn") basedOn = reader.GetAttribute("val", W);
                else if (reader.LocalName == "outlineLvl") level = Level(reader);
            }
            else if (reader is { NodeType: XmlNodeType.EndElement, LocalName: "style" } && id is not null) levels[id] = (level, basedOn);
        });
        foreach (var name in levels.Keys)
        {
            // The style it is based on may be based on another; a circle ends after some steps.
            var at = name;
            for (var steps = 0; steps < 10 && levels.TryGetValue(at, out var style); steps++)
            {
                if (style.Level is { } found)
                {
                    if (found > 0) _levels[name] = found;
                    break;
                }
                if (style.Base is null) break;
                at = style.Base;
            }
        }
    }

    /// <summary>In the file 0 is the first heading and 9 is body text.</summary>
    private static byte Level(XmlReader reader) => Xml.Number(reader.GetAttribute("val", W), 9) is >= 0 and < 9 and var level ? (byte)(level + 1) : (byte)0;

    /// <summary>One part with paragraphs and tables.</summary>
    private void Story(SectionKind kind, string part)
    {
        answer.Section(kind, part);
        var links = Links.Of(package, part, limits);
        var known = new Alternatives(Shapes, "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup", "http://schemas.microsoft.com/office/word/2010/wordprocessingCanvas");
        var story = new Story(answer, _levels, links, kind, part);
        var (root, understood) = (true, false);
        Xml.Read(package, part, limits, reader =>
        {
            if (root && reader.NodeType == XmlNodeType.Element)
            {
                understood = reader.NamespaceURI == W;
                root = false;
            }
            if (!understood && !root) throw new RefusedException(Refusal.Unknown);
            if (!known.Skips(reader)) story.Take(reader);
        });
    }

    internal static byte LevelOf(XmlReader reader) => Level(reader);
}

/// <summary>The paragraphs of one part. Text boxes stand inside a paragraph and come after it.</summary>
internal sealed class Story(Answer answer, Dictionary<string, byte> levels, Links links, SectionKind kind, string part)
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private sealed class Box
    {
        public readonly Runs Paragraph = new();
        public readonly List<(List<Run> Runs, byte Level, byte Depth)> Done = [];
        public readonly Stack<Table> Tables = new();
        public byte Level, ListDepth;
        public RunMarks Hidden;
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

    public void Take(XmlReader reader)
    {
        switch (reader.NodeType)
        {
            case XmlNodeType.Element when reader.NamespaceURI == W:
                var empty = reader.IsEmptyElement;
                var name = reader.LocalName;
                Start(reader, name);
                if (empty) End(name);
                break;
            case XmlNodeType.EndElement when reader.NamespaceURI == W:
                End(reader.LocalName);
                break;
            case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA when _textKind is not null:
                Add(reader.Value, _textKind is "instrText" or "delInstrText" ? RunMarks.FieldCode : RunMarks.None);
                break;
        }
    }

    private RunMarks Changed => _changes.Count > 0 ? _changes.Peek() : RunMarks.None;

    private void Add(string text, RunMarks marks = RunMarks.None) => _box.Paragraph.Add(text, marks | Changed | _box.Hidden);

    private void Start(XmlReader reader, string name)
    {
        switch (name)
        {
            case "p":
                (_box.Level, _box.ListDepth) = (0, 0);
                break;
            case "pStyle": _box.Level = levels.GetValueOrDefault(reader.GetAttribute("val", W) ?? ""); break;
            case "outlineLvl": _box.Level = WordReader.LevelOf(reader); break;
            case "ilvl": _box.ListDepth = (byte)(Math.Clamp(Xml.Number(reader.GetAttribute("val", W)), 0, 8) + 1); break;
            case "numId": if (reader.GetAttribute("val", W) == "0") _box.ListDepth = 0; else if (_box.ListDepth == 0) _box.ListDepth = 1; break;
            case "pPr": _box.PropertiesOfMark = true; break;
            case "r": _box.Hidden = RunMarks.None; break;
            // Inside the properties of a paragraph this is about its mark, not about its text.
            case "vanish" or "webHidden": if (!_box.PropertiesOfMark && reader.IsOn(W)) _box.Hidden = RunMarks.Hidden; break;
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
            case "r": _box.Hidden = RunMarks.None; break;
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
