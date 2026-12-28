using System.Buffers;
using System.Globalization;
using System.Text;
using System.Xml;

namespace Fast.Read;

/// <summary>The cells of an xlsx, sheet by sheet in the order of the workbook.</summary>
internal sealed class SheetReader(Package package, Limits limits, Answer answer)
{
    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const int Columns = AnswerLimits.Columns, Rows = 1_048_576;

    private readonly List<string> _formats = [];
    private readonly List<int> _styles = [];
    private readonly ArrayBufferWriter<byte> _shared = new();
    private readonly List<(int At, int Length)> _texts = [];
    private bool _from1904;
    private int _cells;

    /// <summary>Which limits were reached although reading went on.</summary>
    public Reached Reached { get; private set; }

    private Alternatives Forms() => new(text => answer.Note(NoteKind.UnknownForm, text));

    public void Read(string main)
    {
        var links = Links.Of(package, main, limits);
        var (sheets, names, unknown) = ReadWorkbook(main);
        answer.Document(DocumentKind.Workbook, marks: _from1904 ? DocumentMarks.From1904 : 0);
        // Notes may not come before the document, whose marks are only known after its main part.
        foreach (var text in unknown) answer.Note(NoteKind.UnknownForm, text);
        if (links.Only(package, "styles") is { } styles) ReadStyles(styles);
        if (links.Only(package, "sharedStrings") is { } texts) ReadShared(texts);
        // Without styles every cell has the general format.
        if (_formats.Count == 0) _formats.Add(NumberFormats.BuiltIn(0));
        answer.Formats(_formats);
        foreach (var name in names) answer.Note(NoteKind.Name, name);
        var parts = links.Inside(package, "worksheet").ToDictionary(l => l.Id, l => l.Part);
        foreach (var (name, id, marks) in sheets)
        {
            answer.Section(SectionKind.Sheet, name, marks);
            if (!links.Reaches(package, id)) throw RefusedException.Damaged;
            // A sheet with a chart or an old macro has no cells. The part is listed as not read.
            if (!parts.TryGetValue(id, out var part)) continue;
            ReadSheet(part);
            var comments = Links.Of(package, part, limits).Inside(package, "comments").Select(l => l.Part).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var of in comments) ReadComments(of, name);
        }
    }

    /// <summary>Where the workbook gets data from. The texts are given as they stand there.</summary>
    public void ReadConnections(string main)
    {
        if (Links.Of(package, main, limits).Only(package, "connections") is not { } part) return;
        var name = "";
        var forms = Forms();
        Xml.Read(package, part, limits, root => root.Is("connections", S), reader =>
        {
            if (forms.Skips(reader)) return;
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != S) return;
            if (reader.LocalName == "connection") name = reader.GetAttribute("name") ?? "";
            foreach (var attribute in (ReadOnlySpan<string>)["connection", "command", "serverCommand", "url", "sourceFile", "odcFile"])
                if (reader.GetAttribute(attribute) is { Length: > 0 } value) answer.Note(NoteKind.Outside, $"{name}, {attribute}: {value}");
        });
    }

    private (List<(string Name, string Id, SectionMarks Marks)> Sheets, List<string> Names, List<string> Unknown) ReadWorkbook(string part)
    {
        var sheets = new List<(string, string, SectionMarks)>();
        var names = new List<string>();
        StringBuilder? defined = null;
        var position = new Place();
        // At most each namespace of the part once, so the limit of the names of a part holds for it.
        var unknown = new List<string>();
        // Excel names the folder of the file in a choice without a fallback; it changes with every move and is no content.
        var forms = new Alternatives(unknown.Add) { IgnoresFolder = true };
        Xml.Read(package, part, limits, root => root.Is("workbook", S), reader =>
        {
            NoElementInText(reader, defined is not null);
            if (forms.Skips(reader)) return;
            position.Note(reader, forms);
            if (reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == S)
            {
                if (reader.LocalName switch { "sheet" => !position.In("sheets"), "definedName" => !position.In("definedNames"), "workbookPr" => position.Depth != 1, _ => false })
                    throw RefusedException.Damaged;
                if (reader.LocalName == "workbookPr") _from1904 = Xml.IsTrue(reader.GetAttribute("date1904"));
                else if (reader.LocalName == "sheet")
                {
                    Limits.Keep(sheets.Count);
                    sheets.Add((reader.GetAttribute("name") ?? "", reader.GetAttribute("id", Xml.Office) ?? "", reader.GetAttribute("state") switch { "hidden" => SectionMarks.Hidden, "veryHidden" => SectionMarks.VeryHidden, _ => SectionMarks.None }));
                }
                else if (reader.LocalName == "definedName" && !reader.IsEmptyElement) defined = NameOf(reader);
            }
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && defined is not null) defined.Append(reader.Value);
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Is("definedName", S) && defined is not null)
            {
                Limits.Keep(names.Count);
                names.Add(defined.ToString());
                defined = null;
            }
        });
        return (sheets, names, unknown);
    }

    /// <summary>
    /// The start of the note on a name: the name, the sheet it belongs to when it is not for the whole workbook, and
    /// whether it is hidden. One name can be there once for each sheet.
    /// </summary>
    private static StringBuilder NameOf(XmlReader reader)
    {
        var (name, sheet) = (reader.GetAttribute("name") ?? "", reader.GetAttribute("localSheetId"));
        // With these, a name could pass for another one with a sheet or a mark. Excel allows neither.
        if ($"{name}{sheet}".Any(c => c is '=' or ' ' or '\t' or '\r' or '\n')) throw RefusedException.Damaged;
        var note = new StringBuilder(name);
        if (sheet is not null) note.Append(" localSheetId=").Append(sheet);
        if (Xml.IsTrue(reader.GetAttribute("hidden"))) note.Append(" hidden=1");
        return note.Append(" = ");
    }

    private void ReadStyles(string part)
    {
        var own = new Dictionary<int, string>();
        var used = new List<int>();
        var position = new Place();
        var forms = Forms();
        Xml.Read(package, part, limits, root => root.Is("styleSheet", S), reader =>
        {
            if (forms.Skips(reader)) return;
            position.Note(reader, forms);
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != S) return;
            switch (reader.LocalName)
            {
                case "numFmts" or "cellXfs" when position.Depth != 1: throw RefusedException.Damaged;
                // Outside of its list a format is that of a conditional one, not of cells; a style of another list has no cells.
                case "numFmt" when position.Under("numFmts"):
                    // Taken for 0 when it cannot be read, it would be the format of every cell without one.
                    var (defined, code) = (Index(reader.GetAttribute("numFmtId") ?? ""), reader.GetAttribute("formatCode") ?? "");
                    Limits.Keep(own.Count);
                    // With two codes for one id, programs could differ in which they take; the same one again reads one way.
                    if (!own.TryAdd(defined, code) && own[defined] != code) throw RefusedException.Damaged;
                    break;
                case "xf" when position.Under("cellXfs"):
                    Limits.Keep(used.Count);
                    used.Add(Index(reader.GetAttribute("numFmtId")));
                    break;
            }
        });
        // Cells with the same format share one entry, so that only a real difference counts as one.
        var places = new Dictionary<string, int>();
        foreach (var id in used)
        {
            var format = own.GetValueOrDefault(id) ?? NumberFormats.BuiltIn(id);
            if (!places.TryGetValue(format, out var place))
            {
                places[format] = place = _formats.Count;
                _formats.Add(format);
            }
            _styles.Add(place);
        }
    }

    /// <summary>Kept as UTF-8 in one piece: a workbook may have a million of them.</summary>
    private void ReadShared(string part)
    {
        var text = new TextOfItem();
        var full = false;
        var forms = Forms();
        Xml.Read(package, part, limits, root => root.Is("sst", S), reader =>
        {
            NoElementInText(reader, text.InText);
            if (full || forms.Skips(reader)) return;
            var depth = reader.Depth - forms.Added;
            if (depth != 1 && reader.NodeType == XmlNodeType.Element && reader.Is("si", S)) throw RefusedException.Damaged;
            if (!text.Take(reader, "si", depth)) return;
            var value = answer.Cut(text.Take());
            // Also an empty one takes room in the list.
            if (_shared.WrittenCount + (long)value.Length + (_texts.Count + 1L) * Limits.SharedText > limits.SharedTexts)
            {
                (full, Reached) = (true, Reached | Reached.SharedTexts);
                return;
            }
            _texts.Add((_shared.WrittenCount, value.Length));
            _shared.Write(value);
        });
    }

    private void ReadComments(string part, string sheet)
    {
        answer.Section(SectionKind.Comments, sheet);
        var text = new TextOfItem();
        var (cell, position) = ("", new Place());
        var forms = Forms();
        Xml.Read(package, part, limits, root => root.Is("comments", S), reader =>
        {
            NoElementInText(reader, text.InText);
            if (forms.Skips(reader)) return;
            position.Note(reader, forms);
            if (reader.NodeType == XmlNodeType.Element && reader.Is("comment", S))
                cell = position.In("commentList") ? reader.GetAttribute("ref") ?? "" : throw RefusedException.Damaged;
            if (text.Take(reader, "comment", position.Depth, holder: "text")) answer.Paragraph([new(RunMarks.Reference, cell), new(RunMarks.None, text.Take())]);
        });
    }

    private void ReadSheet(string part)
    {
        var row = new List<RowCell>();
        var (hidden, ranges) = (new bool[Columns + 1], 0);
        // The originals of shared formulas by their id; null when nobody can tell which it is or what it is for.
        var shared = new Dictionary<uint, (string Text, int Row, int Column, Area Area)?>();
        var (number, rowHidden, column, style) = (0, false, 0, 0);
        var (kind, value, formula, inner) = ("", new StringBuilder(), new StringBuilder(), new TextOfItem());
        StringBuilder? into = null;
        uint? sharedId = null;
        var (isShared, range, attributes) = (false, default(Area?), "");
        var (hasValue, inCell, inRow, cellsBegun) = (false, false, false, false);
        var position = new Place();
        // What the cell has had already, and the length of its own text.
        var (hasFormula, hasV, hasIs, inline) = (false, false, false, 0);
        // What the cells of the row take at least when written. A row is one block, so no more than that is collected.
        var held = 0L;
        var forms = Forms();

        void EndCell()
        {
            inCell = false;
            // A value beside its own text would be a second value.
            if (hasIs && value.Length > inline) throw RefusedException.Damaged;
            var text = answer.Shorten(formula.ToString());
            var marks = hidden[column] ? CellMarks.HiddenColumn : 0;
            var from = (Row: 0, Column: 0);
            // A range claims to be the original, also without a text: then nobody can tell for this id. Nor can anybody
            // when the range of the first cannot be read or does not hold that cell itself.
            var first = isShared && range is not null && sharedId is { } unclaimed && !shared.ContainsKey(unclaimed);
            if (first) Limits.Keep(shared.Count);
            if (isShared && range is { } area && sharedId is { } claimed)
                shared[claimed] = first && text.Length > 0 && area.Holds(number, column) ? (text, number, column, area) : null;
            // The original this cell is taken from: none outside of its range.
            var original = isShared && sharedId is { } id && shared.GetValueOrDefault(id) is { } known && known.Area.Holds(number, column) ? known : default((string Text, int Row, int Column, Area Area)?);
            // Some programs take the text of the original instead of this one, so such a cell must not look like any other.
            if (isShared && text.Length > 0 && !first)
                answer.Note(NoteKind.Formula, $"{attributes} from={(original is { } named ? CellName(named.Column, named.Row) : "0")}");
            if (isShared && text.Length == 0)
            {
                // Also without a known original the cell is said to have a formula: it must not look like a plain value.
                marks |= CellMarks.SharedFormula;
                if (original is { } taking) (text, from) = (taking.Text, (taking.Row, taking.Column));
            }
            var taken = marks.HasFlag(CellMarks.SharedFormula);
            if (!hasValue && text.Length == 0 && !taken) return;
            if (++_cells > limits.Answer.Cells) throw new ReachedException(Reached.Cells);
            // Without a value there is none to read in another way, and no shared text is pointed to: an empty cell.
            var cell = MakeCell(column, !hasValue && (taken || kind == "s") ? "n" : kind, value.ToString(), text, marks, style) with { FromRow = from.Row, FromColumn = from.Column };
            if ((held += 22 + cell.Value.Length + cell.Formula.Length + cell.Shown.Length) > Answer.Longest) throw new ReachedException(Reached.Answer);
            row.Add(cell);
        }

        Xml.Read(package, part, limits, root => root.Is("worksheet", S), reader =>
        {
            NoElementInText(reader, into is not null || inner.InText);
            if (forms.Skips(reader)) return;
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (into is not null) into.Append(reader.Value);
                else if (inCell) inner.Take(reader, "is", 0);
                return;
            }
            position.Note(reader, forms);
            if (reader.NamespaceURI != S) return;
            var (start, empty) = (reader.NodeType == XmlNodeType.Element, reader.IsEmptyElement);
            // Outside of a cell they would belong to none, and leaving them out would hide them. A value or formula inside
            // the own text of a cell could be taken for that of the cell or for none.
            if (start && (!inCell && reader.LocalName is "v" or "f" or "t" or "is" || inner.InItem && reader.LocalName is "v" or "f"))
                throw RefusedException.Damaged;
            // Wrapped in something else, programs could differ in whether they are part of the sheet.
            if (start && reader.LocalName switch { "row" => !position.In("sheetData"), "col" => !position.In("cols"), "mergeCell" => !position.In("mergeCells"), "c" => position.Depth != 3, "v" or "f" or "is" => position.Depth != 4, _ => false })
                throw RefusedException.Damaged;
            // Which columns are hidden must be known before their cells are read, or the mark would be lost.
            if (start && position.Depth == 1)
            {
                if (reader.LocalName == "cols" && cellsBegun) throw RefusedException.Damaged;
                cellsBegun |= reader.LocalName == "sheetData";
            }
            switch (reader.LocalName)
            {
                case "col" when start && Xml.IsTrue(reader.GetAttribute("hidden")):
                    var (first, last) = (Math.Max(Index(reader.GetAttribute("min")), 1), Math.Min(Index(reader.GetAttribute("max")), Columns));
                    if (first > last) break;
                    // Ranges of a sheet do not overlap, so there are no more than columns; a mark left out would be lost.
                    if (ranges++ >= Columns) throw RefusedException.Damaged;
                    hidden.AsSpan(first, last - first + 1).Fill(true);
                    break;
                case "row":
                    if (start)
                    {
                        if (inRow) throw RefusedException.Damaged;
                        // Numbers may be left out and then go on from the last one.
                        var next = reader.GetAttribute("r") is { } given ? Index(given) : number + 1;
                        if (next <= number || next > Rows) throw RefusedException.Damaged;
                        (number, rowHidden, column) = (next, Xml.IsTrue(reader.GetAttribute("hidden")), 0);
                        row.Clear();
                        held = 0;
                    }
                    inRow = start && !empty;
                    if ((!start || empty) && row.Count > 0) answer.SheetRow(number, rowHidden, row);
                    break;
                case "c":
                    if (start)
                    {
                        if (!inRow || inCell) throw RefusedException.Damaged;
                        var at = reader.GetAttribute("r") is { } place ? ColumnOf(place, number) : column + 1;
                        if (at <= column || at > Columns) throw RefusedException.Damaged;
                        (column, kind, style, sharedId, hasValue, inCell) = (at, reader.GetAttribute("t") ?? "n", Index(reader.GetAttribute("s")), null, false, true);
                        // Another style in its place could show a number as a date. 0 is there also without a list of styles.
                        if (style >= Math.Max(_styles.Count, 1)) throw RefusedException.Damaged;
                        // Taken for a number, it would look like the same cell of that kind.
                        if (kind is not ("n" or "s" or "str" or "inlineStr" or "b" or "e" or "d")) throw RefusedException.Damaged;
                        (isShared, range) = (false, null);
                        (hasFormula, hasV, hasIs, inline) = (false, false, false, 0);
                        value.Clear();
                        formula.Clear();
                    }
                    if (!start || empty) EndCell();
                    break;
                case "v" when inCell:
                    if (start && hasV) throw RefusedException.Damaged;
                    into = start && !empty ? value : null;
                    (hasValue, hasV) = (true, true);
                    break;
                case "f" when inCell:
                    if (start && hasFormula) throw RefusedException.Damaged;
                    hasFormula = true;
                    if (start && reader.GetAttribute("t") is { } form)
                    {
                        if (form == "shared")
                        {
                            (isShared, sharedId, range) = (true, SharedId(reader.GetAttribute("si")), reader.GetAttribute("ref") is { } cells ? Area.Of(cells) : null);
                            // Only a text of its own in a cell that is not the first original is noted. A sheet can have
                            // millions of shared formulas, so the note is made for those alone.
                            var mayNote = !empty && !(range is not null && sharedId is { } own && !shared.ContainsKey(own));
                            attributes = SpecialFormula(reader, column, number, mayNote);
                        }
                        else if (form != "normal") answer.Note(NoteKind.Formula, SpecialFormula(reader, column, number));
                    }
                    into = start && !empty ? formula : null;
                    break;
                case "mergeCell" when start: answer.Note(NoteKind.Joined, reader.GetAttribute("ref") ?? ""); break;
                default:
                    if (inCell && start && reader.LocalName == "is")
                    {
                        // In a cell of another kind it would pass for the stored value, such as the index of a shared text.
                        if (hasIs || kind != "inlineStr") throw RefusedException.Damaged;
                        hasIs = true;
                    }
                    if (inCell && inner.Take(reader, "is", position.Depth))
                    {
                        var own = inner.Take();
                        inline = own.Length;
                        value.Append(own);
                        hasValue = true;
                    }
                    break;
            }
        });
    }

    /// <summary>
    /// A formula, value, text or defined name holds text alone: with an element in it, also an AlternateContent, programs
    /// could differ in what belongs to it. Asked before the alternatives are.
    /// </summary>
    private static void NoElementInText(XmlReader reader, bool inText)
    {
        if (inText && reader.NodeType == XmlNodeType.Element) throw RefusedException.Damaged;
    }

    /// <summary>
    /// A number from 0, such as one that points into a list; 0 when it is not there at all. Anything else is not taken
    /// for a default, which would read something other than what stands there.
    /// </summary>
    private static int Index(string? value) =>
        value is null ? 0 : Xml.Number(value.Trim(' ', '\t', '\r', '\n'), -1) is >= 0 and var index ? index : throw RefusedException.Damaged;

    /// <summary>The id of a shared formula, which is a number, so that "0" and "00" are one.</summary>
    private static uint? SharedId(string? value) =>
        value is null ? null
        : uint.TryParse(value.AsSpan().Trim(" \t\r\n"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id
        : throw RefusedException.Damaged;

    /// <summary>What a formula of a special kind says about itself, which its text alone does not tell.</summary>
    /// <param name="build">Without it the attributes are only checked and the note is empty.</param>
    private static string SpecialFormula(XmlReader reader, int column, int row, bool build = true)
    {
        var note = build ? new StringBuilder(CellName(column, row)) : null;
        foreach (var name in (ReadOnlySpan<string>)["t", "ref", "dt2D", "dtr", "r1", "r2", "del1", "del2", "aca"])
        {
            if (reader.GetAttribute(name) is not { } value) continue;
            // With these in a value, two different formulas could give the same note.
            if (value.Any(c => c == '=' || char.IsWhiteSpace(c))) throw RefusedException.Damaged;
            note?.Append(' ').Append(name).Append('=').Append(value);
        }
        return note?.ToString() ?? "";
    }

    private static string CellName(int column, int row)
    {
        var name = row.ToString(CultureInfo.InvariantCulture);
        for (; column > 0; column = (column - 1) / 26) name = (char)('A' + (column - 1) % 26) + name;
        return name;
    }

    private RowCell MakeCell(int column, string kind, string value, string formula, CellMarks marks, int style)
    {
        var format = _styles.Count > 0 ? _styles[style] : 0;
        RowCell Of(CellKind what, ReadOnlyMemory<byte> bytes, string shown = "") => new(column, what, marks, format, bytes, formula, shown);
        ReadOnlyMemory<byte> own = answer.Cut(value);
        switch (kind)
        {
            case "s":
                var index = Xml.Number(value, -1);
                if (index >= 0 && index < _texts.Count) return Of(CellKind.Text, _shared.WrittenMemory.Slice(_texts[index].At, _texts[index].Length));
                // Left out because of a limit is not the same as pointing to nothing.
                return index >= 0 && Reached.HasFlag(Reached.SharedTexts) ? Of(CellKind.Text, default) : throw RefusedException.Damaged;
            case "str" or "inlineStr": return Of(CellKind.Text, own);
            case "b": return Of(CellKind.Truth, own, value switch { "1" => "TRUE", "0" => "FALSE", _ => "" });
            case "e": return Of(CellKind.Error, own);
            case "d": return Of(CellKind.Date, own);
            default: return own.IsEmpty ? Of(CellKind.Empty, own) : Of(CellKind.Number, own, NumberFormats.Show(value, format < _formats.Count ? _formats[format] : "", _from1904));
        }
    }

    /// <summary>The column of "BC12", whose row must be the one it stands in.</summary>
    private static int ColumnOf(string place, int row)
    {
        var (column, at) = (0, 0);
        for (; at < place.Length && at < 3 && place[at] is >= 'A' and <= 'Z'; at++) column = column * 26 + place[at] - 'A' + 1;
        return at > 0 && int.TryParse(place.AsSpan(at), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number == row ? column : throw RefusedException.Damaged;
    }

    /// <summary>Where an element stands in a part, the alternatives around it left aside.</summary>
    private struct Place
    {
        // What a part has at most once (maxOccurs 1 in the schema): with two, programs could differ in which counts.
        private static readonly string[] Single = ["workbookPr", "sheets", "definedNames", "numFmts", "cellXfs", "sheetData", "mergeCells", "commentList"];
        private int _had;
        /// <summary>The last element at depth 1, the parent of all at depth 2; null for one of another namespace.</summary>
        private string? _list;
        public int Depth;

        public void Note(XmlReader reader, Alternatives forms)
        {
            Depth = reader.Depth - forms.Added;
            if (Depth != 1 || reader.NodeType != XmlNodeType.Element) return;
            _list = reader.NamespaceURI == S ? reader.LocalName : null;
            var one = Array.IndexOf(Single, _list);
            if (one < 0) return;
            if ((_had & 1 << one) != 0) throw RefusedException.Damaged;
            _had |= 1 << one;
        }

        public readonly bool In(string list) => Depth == 2 && _list == list;

        /// <summary>For an element that counts only in this list, where it must be a child of it.</summary>
        public readonly bool Under(string list) => _list == list && (Depth == 2 ? true : throw RefusedException.Damaged);
    }

    /// <summary>The cells a shared formula is for. The default holds none.</summary>
    private readonly record struct Area(int Top, int Left, int Bottom, int Right)
    {
        public bool Holds(int row, int column) => row >= Top && row <= Bottom && column >= Left && column <= Right;

        /// <summary>That of "A1" or "A1:B2", top left first; the default for anything else.</summary>
        public static Area Of(ReadOnlySpan<char> text)
        {
            var colon = text.IndexOf(':');
            if (!Cell(colon < 0 ? text : text[..colon], out var top, out var left)) return default;
            var (bottom, right) = (top, left);
            if (colon >= 0 && !Cell(text[(colon + 1)..], out bottom, out right)) return default;
            return top <= bottom && left <= right ? new(top, left, bottom, right) : default;
        }

        private static bool Cell(ReadOnlySpan<char> text, out int row, out int column)
        {
            var at = 0;
            (row, column) = (0, 0);
            for (; at < text.Length && at < 3 && char.IsAsciiLetterUpper(text[at]); at++) column = column * 26 + text[at] - 'A' + 1;
            // No zero in front: a row is written in one way.
            return column is > 0 and <= Columns && at < text.Length && text[at] != '0'
                && int.TryParse(text[at..], NumberStyles.None, CultureInfo.InvariantCulture, out row) && row is > 0 and <= Rows;
        }
    }

    /// <summary>The text of a shared text, a cell with its own text or a comment, without the help for reading it aloud.</summary>
    private sealed class TextOfItem
    {
        private readonly StringBuilder _text = new();
        private bool _inItem, _inText, _inHelp, _inRun;
        // Where the item stands, and the element whose children its runs and texts are.
        private int _depth, _holds;
        private const int Nowhere = -10, Past = -20;
        // Whether the item has had a text of its own (1), and the run it is in one (2).
        private int _had;

        public bool InText => _inText;

        public bool InItem => _inItem;

        /// <summary>True at the end of the element <paramref name="item"/>.</summary>
        /// <param name="depth">
        /// Where the element stands without the alternatives around it. A run must be a child of the item, and a text one
        /// of the item or of a run.
        /// </param>
        /// <param name="holder">A child of the item that runs and texts stand in instead of the item itself.</param>
        public bool Take(XmlReader reader, string item, int depth, string? holder = null)
        {
            var start = reader.NodeType == XmlNodeType.Element;
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (_inText && !_inHelp) _text.Append(reader.Value);
                return false;
            }
            if (reader.NamespaceURI != S) return false;
            // A text outside of an item, or an item inside another, would let the text of one reach the next.
            if (start && (reader.LocalName == item ? _inItem : reader.LocalName == "t" && !_inItem)) throw RefusedException.Damaged;
            // The help for reading aloud is left out whole, so what is in it has no place to be checked.
            if (start && _inItem && !_inHelp
                && reader.LocalName switch { "r" => depth != _holds + 1, "t" => depth != _holds + 1 && !(_inRun && depth == _holds + 2), _ => false })
                throw RefusedException.Damaged;
            // All in the help is left out, so anywhere else than where it belongs texts would be lost without a word.
            if (start && _inItem && !_inHelp && reader.LocalName == "rPh" && depth != _holds + 1) throw RefusedException.Damaged;
            // The item and each run have one text; of two, programs could differ in which they take.
            if (start && _inItem && !_inHelp && reader.LocalName == "t")
            {
                var its = depth == _holds + 1 ? 1 : 2;
                if ((_had & its) != 0) throw RefusedException.Damaged;
                _had |= its;
            }
            if (reader.LocalName == holder)
            {
                if (start && _inItem && depth == _depth + 1)
                {
                    // Programs could differ in which of two they take.
                    if (_holds != Nowhere) throw RefusedException.Damaged;
                    _holds = reader.IsEmptyElement ? Past : depth;
                }
                else if (!start && depth == _holds) _holds = Past;
            }
            if (reader.LocalName == item) (_inItem, _inRun, _depth, _holds, _had) = (start && !reader.IsEmptyElement, false, depth, holder is null ? depth : Nowhere, 0);
            else if (reader.LocalName == "r") (_inRun, _had) = (start && !reader.IsEmptyElement, _had & 1);
            else if (reader.LocalName == "t") _inText = start && !reader.IsEmptyElement;
            else if (reader.LocalName == "rPh") _inHelp = start && !reader.IsEmptyElement;
            return reader.LocalName == item && (!start || reader.IsEmptyElement);
        }

        public string Take()
        {
            var text = _text.ToString();
            _text.Clear();
            return text;
        }
    }
}
