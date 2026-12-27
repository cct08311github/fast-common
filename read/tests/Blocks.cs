using Xunit;
using System.IO.Compression;
using System.Text;

namespace Fast.Read.Tests;

/// <summary>Reads a document and writes the answer as lines of text, which are easy to compare.</summary>
internal static class Blocks
{
    public static List<string> Of(byte[] document, byte mode = 1, byte encoding = 0)
    {
        var output = new MemoryStream();
        Assert.True(Document.Read(new MemoryStream(Input(document, mode, encoding)), output));
        return Lines(output.ToArray(), (Purpose)mode);
    }

    public static byte[] Input(byte[] document, byte mode = 1, byte encoding = 0) => DocumentAnswer.Question(document, (Purpose)mode, (TextEncoding)encoding);

    /// <summary>With the parser that other programs use, so that both ends are tested.</summary>
    public static List<string> Lines(byte[] answer, Purpose purpose = Purpose.Show) => ["ready 1", .. DocumentAnswer.Read(answer, purpose, 0).Select(Line)];

    private static string Line(Block block) => block switch
    {
        DocumentBlock b => $"document {b.Kind} {(int)b.Encoding} {(int)b.Marks}",
        SectionBlock b => $"{b.Kind} {(int)b.Marks} {b.Name}".TrimEnd(' '),
        ParagraphBlock b => $"p{b.Level}.{b.Depth}.{(int)b.End} {Runs(b.Runs)}".TrimEnd(' '),
        TableRowBlock b => $"tr{(b.First ? 1 : 0)} {string.Join(" | ", b.Cells.Select(Runs))}",
        SheetRowBlock b => $"row {b.Number} {(b.Hidden ? 1 : 0)} {string.Join(" | ", b.Cells.Select(c => $"{c.Column}:{c.Kind}{(int)c.Marks} f{c.Format} '{c.Value}' ={c.Formula} ~{c.Shown}{From(c)}"))}",
        FormatsBlock b => $"formats {string.Join(" | ", b.Formats)}",
        PartBlock b => $"part {(b.Read ? 1 : 0)} {b.Size} {b.Sha256[..8]} {b.Name}",
        NoteBlock b => $"{b.Kind} {b.Text}",
        EndBlock b => $"end {(b.Complete ? 1 : 0)} {b.Reached}",
        RefusedBlock b => $"refused {b.Reason}",
        _ => throw new InvalidDataException(),
    };

    /// <summary>Where a formula is taken from, "?" when nobody can tell.</summary>
    private static string From(Cell cell)
    {
        if (!cell.Marks.HasFlag(CellMarks.SharedFormula)) return "";
        if (cell.TakenFrom is not var (row, column)) return " <?";
        var letters = "";
        for (; column > 0; column = (column - 1) / 26) letters = (char)('A' + (column - 1) % 26) + letters;
        return $" <{letters}{row}";
    }

    private static string Runs(IReadOnlyList<Run> runs) => string.Concat(runs.Select(r => r.Marks == RunMarks.None ? r.Text : $"<{r.Marks}:{r.Text}>"));
}

/// <summary>Documents made of a few parts, as Office would write them.</summary>
internal static class Make
{
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static byte[] Zip(params (string Name, string Content)[] parts)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in parts)
            {
                using var part = zip.CreateEntry(name).Open();
                part.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return file.ToArray();
    }

    /// <summary>Links as "id kind target"; a target with a colon is outside.</summary>
    public static string Links(params string[] links) =>
        "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>" + string.Concat(links.Select(l => l.Split(' ')).Select(l =>
            $"<Relationship Id='{l[0]}' Type='{Office}/{l[1]}' Target='{l[2]}'{(l[2].Contains(':') ? " TargetMode='External'" : "")}/>")) + "</Relationships>";

    public static byte[] Word(string body, params (string Name, string Content)[] more) => Zip(
        [("_rels/.rels", Links("r1 officeDocument word/document.xml")), ("word/document.xml", WordPart("document", $"<w:body>{body}</w:body>")), .. more]);

    public static string WordPart(string root, string content) =>
        $"<w:{root} xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main' xmlns:r='{Office}' xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:wps='http://schemas.microsoft.com/office/word/2010/wordprocessingShape' xmlns:new='urn:new'>{content}</w:{root}>";

    public static byte[] Workbook(string sheet, string shared = "", string styles = "", string properties = "", string names = "", string? links = null, string before = "", params (string Name, string Content)[] more) => Zip(
        [("_rels/.rels", Links("r1 officeDocument xl/workbook.xml")),
        ("xl/workbook.xml", Sheet("workbook", $"{before}<workbookPr {properties}/><sheets><sheet name='一' sheetId='1' r:id='r1'/><sheet name='二' sheetId='2' state='veryHidden' r:id='r2'/></sheets><definedNames>{names}</definedNames>")),
        ("xl/_rels/workbook.xml.rels", Links(["r1 worksheet worksheets/sheet1.xml", "r2 worksheet worksheets/sheet2.xml", "r3 sharedStrings sharedStrings.xml", "r4 styles styles.xml", .. (links ?? "r8 none none.xml").Split(';')])),
        ("xl/sharedStrings.xml", Sheet("sst", shared)), ("xl/styles.xml", Sheet("styleSheet", styles)),
        ("xl/worksheets/sheet1.xml", Sheet("worksheet", sheet)), ("xl/worksheets/sheet2.xml", Sheet("worksheet", "<sheetData/>")), .. more]);

    public static string Sheet(string root, string content) => $"<{root} xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main' xmlns:r='{Office}'>{content}</{root}>";

    public static string Slide(string root, string content) =>
        $"<p:{root} xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main' xmlns:r='{Office}'>{content}</p:{root}>";
}
