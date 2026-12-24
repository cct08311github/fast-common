using Xunit;
using System.Buffers.Binary;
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
        return Lines(output.ToArray());
    }

    public static byte[] Input(byte[] document, byte mode = 1, byte encoding = 0)
    {
        var input = new byte[8 + document.Length];
        (input[0], input[1], input[2]) = (1, mode, encoding);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4), document.Length);
        document.CopyTo(input, 8);
        return input;
    }

    private static List<string> Lines(byte[] answer)
    {
        var lines = new List<string>();
        for (var at = 0; at < answer.Length;)
        {
            var type = answer[at];
            var length = BinaryPrimitives.ReadInt32LittleEndian(answer.AsSpan(at + 1));
            var block = new Taker(answer.AsMemory(at + 5, length));
            lines.Add(Line(type, block));
            Assert.True(block.IsEmpty, $"Block {type} is longer than its content.");
            at += 5 + length;
        }
        return lines;
    }

    private static string Line(byte type, Taker b) => type switch
    {
        1 => $"ready {b.Byte()}",
        2 => $"document {(DocumentKind)b.Byte()} {b.Byte()} {b.Byte()}",
        3 => $"{(SectionKind)b.Byte()} {b.Byte()} {b.Text()}".TrimEnd(' '),
        4 => $"p{b.Byte()}.{b.Byte()}.{b.Byte()} {Runs(b)}".TrimEnd(' '),
        5 => $"tr{b.Byte()} {string.Join(" | ", b.List(() => Runs(b)))}",
        6 => $"row {b.Number()} {b.Byte()} {string.Join(" | ", b.List(() => $"{b.Number()}:{(CellKind)b.Byte()}{b.Byte()} f{b.Number()} '{b.Text()}' ={b.Text()} ~{b.Text()}"))}",
        7 => $"formats {string.Join(" | ", b.List(b.Text))}",
        8 => $"part {b.Byte()} {b.Long()} {Convert.ToHexString(b.Bytes(32))[..8]} {b.Text()}",
        9 => $"{(NoteKind)b.Byte()} {b.Text()}",
        10 => $"end {b.Byte()} {(Reached)b.Number()}",
        11 => $"refused {(Refusal)b.Byte()}",
        _ => throw new InvalidDataException(),
    };

    private static string Runs(Taker b) => string.Concat(b.List(() =>
    {
        var marks = (RunMarks)b.Short();
        return marks == RunMarks.None ? b.Text() : $"<{marks}:{b.Text()}>";
    }));

    private sealed class Taker(ReadOnlyMemory<byte> rest)
    {
        public bool IsEmpty => rest.IsEmpty;

        public byte[] Bytes(int count)
        {
            var bytes = rest[..count].ToArray();
            rest = rest[count..];
            return bytes;
        }

        public byte Byte() => Bytes(1)[0];
        public ushort Short() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
        public int Number() => BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));
        public long Long() => BinaryPrimitives.ReadInt64LittleEndian(Bytes(8));
        public string Text() => new UTF8Encoding(false, true).GetString(Bytes(Number()));

        public List<string> List(Func<string> one)
        {
            var all = new List<string>();
            for (var left = Number(); left > 0; left--) all.Add(one());
            return all;
        }
    }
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

    public static byte[] Workbook(string sheet, string shared = "", string styles = "", string properties = "", string names = "", params (string Name, string Content)[] more) => Zip(
        [("_rels/.rels", Links("r1 officeDocument xl/workbook.xml")),
        ("xl/workbook.xml", Sheet("workbook", $"<workbookPr {properties}/><sheets><sheet name='一' sheetId='1' r:id='r1'/><sheet name='二' sheetId='2' state='veryHidden' r:id='r2'/></sheets><definedNames>{names}</definedNames>")),
        ("xl/_rels/workbook.xml.rels", Links("r1 worksheet worksheets/sheet1.xml", "r2 worksheet worksheets/sheet2.xml", "r3 sharedStrings sharedStrings.xml", "r4 styles styles.xml")),
        ("xl/sharedStrings.xml", Sheet("sst", shared)), ("xl/styles.xml", Sheet("styleSheet", styles)),
        ("xl/worksheets/sheet1.xml", Sheet("worksheet", sheet)), ("xl/worksheets/sheet2.xml", Sheet("worksheet", "<sheetData/>")), .. more]);

    public static string Sheet(string root, string content) => $"<{root} xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main' xmlns:r='{Office}'>{content}</{root}>";

    public static string Slide(string root, string content) =>
        $"<p:{root} xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main' xmlns:r='{Office}'>{content}</p:{root}>";
}
