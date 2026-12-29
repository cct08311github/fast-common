using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;

namespace Fast.Read.Tests;

/// <summary>
/// cases/answers.json holds answers of the reader and wrong ones, for the parsers in C# and in Rust. It is made here:
/// with FAST_WRITE_CASES set, the file is written instead of compared.
/// </summary>
public sealed class AnswerTests
{
    private sealed record Good(string Answer, string[] Lines);
    private sealed record Bad(string Why, string Answer);
    private sealed record Cases(Good[] Good, Bad[] Bad);

    private static readonly JsonSerializerOptions Style = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };

    private static byte[] Answered(byte[] document)
    {
        var output = new MemoryStream();
        Assert.True(Document.Read(new MemoryStream(Blocks.Input(document)), output));
        return output.ToArray();
    }

    private static byte[] Block(byte type, params byte[] content) => [type, .. BitConverter.GetBytes(content.Length), .. content];
    private static byte[] Row(params byte[] cells) => Block(6, [1, 0, 0, 0, 0, .. cells]);
    private static byte[] Cell(byte column, byte kind = 1, byte marks = 0, byte format = 0) => [column, 0, 0, 0, kind, marks, format, .. new byte[15]];
    // A cell that takes its formula, with its place; and the same with a formula "a".
    private static byte[] Taken(uint row, uint column) => [.. Cell(1, marks: 2), .. BitConverter.GetBytes(row), .. BitConverter.GetBytes(column)];
    private static byte[] WithFormula(uint row, uint column) => [1, 0, 0, 0, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, (byte)'a', 0, 0, 0, 0, .. BitConverter.GetBytes(row), .. BitConverter.GetBytes(column)];

    private static Cases Make()
    {
        var word = Tests.Make.Word("<w:p><w:pPr><w:outlineLvl w:val='0'/></w:pPr><w:r><w:t>字</w:t></w:r><w:del><w:r><w:delText>x</w:delText></w:r></w:del></w:p><w:tbl><w:tr><w:tc><w:p><w:r><w:t>1</w:t></w:r></w:p></w:tc><w:tc/></w:tr></w:tbl>", ("word/vbaProject.bin", "abc"));
        var sheet = Tests.Make.Workbook("<cols><col min='2' max='2' hidden='1'/></cols><sheetData><row r='3' hidden='1'><c r='A3' s='0'><v>1.5</v></c><c r='B3' t='str'><f>A3</f><v>好</v></c></row>" +
            "<row r='4'><c r='A4'><f t='shared' ref='A4:B4' si='0'>A3*2</f><v>3</v></c><c r='B4'><f t='shared' si='0'/><v>3</v></c><c r='C4'><f t='shared' si='9'/></c><c r='D4'><f t='array' ref='D4:D5'>A3:A4</f><v>1.5</v></c></row></sheetData>", styles: "<cellXfs><xf numFmtId='9'/></cellXfs>", properties: "date1904='1'");
        // The last kind of note.
        var unknown = Tests.Make.Word("<mc:AlternateContent><mc:Choice Requires='new'/></mc:AlternateContent>");
        byte[][] documents = [[], [0xEF, 0xBB, 0xBF, .. "a\r\n"u8], [0xFF, 0xA4], word, sheet, "PK\x03\x04"u8.ToArray(), unknown];
        // And what no document here gives: every limit at once, and the highest level and depth.
        byte[][] edges =
        [
            [.. Block(1, 1), .. Block(2, 3, 0, 0), .. Block(10, 0, 31, 0, 0, 0)],
            [.. Block(1, 1), .. Block(2, 1, 5, 2), .. Block(3, 1, 0, 0, 0, 0, 0), .. Block(4, 9, 9, 3, 0, 0, 0, 0), .. Block(10, 1, 0, 0, 0, 0)],
            // What the reader never writes and the parsers do not check (read/SPEC.md): a header of a docx that is very
            // hidden, with a line that ends as in a plain text.
            [.. Block(1, 1), .. Block(2, 2, 0, 0), .. Block(3, 2, 2, 0, 0, 0, 0), .. Block(4, 0, 0, 1, 0, 0, 0, 0), .. Block(10, 1, 0, 0, 0, 0)],
        ];
        var good = documents.Select(Answered).Concat(edges).Select(a => new Good(Convert.ToHexStringLower(a), Blocks.Lines(a)[1..].ToArray())).ToArray();

        // The version is still 1 on purpose: the reader and the parser are taken from the same commit (read/SPEC.md).
        byte[] sheetSection = Block(3, 8, 0, 0, 0, 0, 0), comments = Block(3, 6, 0, 0, 0, 0, 0), emptyRow = Row([0, 0, 0, 0]);
        byte[] secondRow = Block(6, 2, 0, 0, 0, 0, 0, 0, 0, 0);
        byte[] ready = Block(1, 1), text = Block(2, 1, 1, 0), end = Block(10, 1, 0, 0, 0, 0), part = Block(10, 0, 0, 0, 0, 0), refused = Block(11, 1), formats = Block(7, 1, 0, 0, 0, 0, 0, 0, 0);
        byte[] docx = Block(2, 2, 0, 0), book = Block(2, 3, 0, 0), body = Block(3, 1, 0, 0, 0, 0, 0);
        (string Why, byte[][] Blocks)[] wrong =
        [
            ("nothing before the document", [text, end]), ("another version", [Block(1, 2), text, end]), ("ready twice", [ready, ready, text, end]),
            ("no document", [ready, end]), ("two documents", [ready, text, text, end]), ("content before the document", [ready, Block(9, 1, 0, 0, 0, 0), text, end]),
            ("no end", [ready, text]), ("something after the end", [ready, text, end, end]), ("a byte after the end", [ready, text, end, [0]]),
            ("refused and complete", [ready, refused, end]), ("something after a refusal", [ready, refused, text, part]), ("refused twice", [ready, refused, refused, part]),
            ("complete in spite of a limit", [ready, text, Block(10, 1, 1, 0, 0, 0)]), ("an unknown limit", [ready, text, Block(10, 0, 32, 0, 0, 0)]),
            ("an unknown block", [ready, text, Block(12), end]), ("an unknown kind", [ready, Block(2, 5, 0, 0), end]), ("kind 0", [ready, Block(2, 0, 0, 0), end]),
            ("an unknown mark", [ready, text, Block(4, 0, 0, 0, 1, 0, 0, 0, 128, 0, 0, 0, 0, 0), end]), ("more in a block", [ready, text, Block(9, 1, 0, 0, 0, 0, 0), end]),
            ("less in a block", [ready, text, Block(9, 1, 1, 0, 0, 0), end]), ("not UTF-8", [ready, text, Block(9, 1, 1, 0, 0, 0, 0xFF), end]),
            ("a surrogate in UTF-8", [ready, text, Block(9, 1, 3, 0, 0, 0, 0xED, 0xA0, 0x80), end]), ("a huge list", [ready, text, Block(7, 255, 255, 255, 255), end]),
            ("a huge text", [ready, text, Block(9, 1, 255, 255, 255, 255), end]), ("a huge block", [ready, text, [9, 255, 255, 255, 255], end]),
            ("a negative size", [ready, docx, Block(8, [0, 0, 0, 0, 0, 0, 0, 0, 128, .. new byte[36]]), end]),
            ("a cell without formats", [ready, book, sheetSection, Row([1, 0, 0, 0, .. Cell(1)]), end]), ("columns out of order", [ready, book, formats, sheetSection, Row([2, 0, 0, 0, .. Cell(2), .. Cell(1)]), end]), ("column 0", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Cell(0)]), end]),
            ("a format that is not there", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Cell(1, format: 1)]), end]), ("an unknown kind of cell", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Cell(1, 6)]), end]),
            ("row 0", [ready, book, sheetSection, Block(6, 0, 0, 0, 0, 0, 0, 0, 0, 0), end]),
            ("a place without a row", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. WithFormula(0, 1)]), end]), ("a place without a column", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. WithFormula(1, 0)]), end]),
            ("no place but a formula", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. WithFormula(0, 0)]), end]), ("a place below the last row", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. WithFormula(1_048_577, 1)]), end]),
            ("a place right of the last column", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. WithFormula(1, 16_385)]), end]), ("the place is missing", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Cell(1, marks: 2)]), end]),
            ("a place without a formula", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Taken(1, 1)]), end]),
            ("no formula and no row", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Taken(0, 1)]), end]), ("no formula and no column", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Taken(1, 0)]), end]),
            ("a row outside of a sheet", [ready, book, emptyRow, end]), ("a row in the comments of a sheet", [ready, book, sheetSection, comments, emptyRow, end]),
            ("a row twice", [ready, book, sheetSection, emptyRow, emptyRow, end]), ("rows out of order", [ready, book, sheetSection, secondRow, emptyRow, end]),
            ("a paragraph in a sheet", [ready, book, sheetSection, Block(4, 0, 0, 0, 0, 0, 0, 0), end]), ("a row of a table in a sheet", [ready, book, sheetSection, Block(5, 0, 0, 0, 0, 0), end]),
            ("formats after a sheet", [ready, book, formats, sheetSection, formats, end]),
            ("a note of kind 0", [ready, text, Block(9, 0, 0, 0, 0, 0), end]), ("a note of kind 8", [ready, text, Block(9, 8, 0, 0, 0, 0), end]),
            ("incomplete without a reason", [ready, text, Block(10, 0, 0, 0, 0, 0)]), ("no document and no reason", [ready, Block(10, 0, 0, 0, 0, 0)]),
            ("a limit after a refusal", [ready, refused, Block(10, 0, 1, 0, 0, 0)]),
            ("complete given as 2", [ready, text, Block(10, 2, 0, 0, 0, 0)]), ("the first row given as 2", [ready, docx, body, Block(5, 2, 0, 0, 0, 0), end]),
            ("a hidden row given as 2", [ready, book, sheetSection, Block(6, 1, 0, 0, 0, 2, 0, 0, 0, 0), end]), ("a read part given as 2", [ready, docx, Block(8, [2, .. new byte[44]]), end]),
            ("marks 3 of a section", [ready, text, Block(3, 1, 3, 0, 0, 0, 0), end]), ("marks 4 of a cell", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, .. Cell(1, marks: 4)]), end]),
            ("section of kind 0", [ready, docx, Block(3, 0, 0, 0, 0, 0, 0), end]), ("section of kind 11", [ready, docx, Block(3, 11, 0, 0, 0, 0, 0), end]),
            ("an unknown encoding", [ready, Block(2, 1, 6, 0), end]), ("an unknown reason", [ready, Block(11, 5), part]), ("reason 0", [ready, Block(11, 0), part]),
            ("an unknown mark of a document", [ready, Block(2, 3, 0, 8), end]), ("an unknown mark of a run beyond the first byte", [ready, text, Block(4, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0), end]),
            ("a format that only the formats before had", [ready, book, Block(7, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), formats, sheetSection, Row([1, 0, 0, 0, .. Cell(1, format: 1)]), end]),
            ("an unknown line end", [ready, text, Block(4, 0, 0, 4, 0, 0, 0, 0), end]), ("level 10", [ready, text, Block(4, 10, 0, 0, 0, 0, 0, 0), end]),
            ("depth 10", [ready, text, Block(4, 0, 10, 0, 0, 0, 0, 0), end]),
            ("a plain text without encoding", [ready, Block(2, 1, 0, 0), end]), ("an encoding of a Word document", [ready, Block(2, 2, 1, 0), end]),
            ("a guess in a workbook", [ready, Block(2, 3, 0, 2), end]), ("dates from 1904 in slides", [ready, Block(2, 4, 0, 4), end]),
            ("a byte order mark that was guessed", [ready, Block(2, 1, 1, 3), end]),
            ("a sheet in a Word document", [ready, docx, sheetSection, end]), ("a body in a workbook", [ready, book, body, end]),
            ("a slide in a plain text", [ready, text, Block(3, 9, 0, 0, 0, 0, 0), end]), ("a header in slides", [ready, Block(2, 4, 0, 0), Block(3, 2, 0, 0, 0, 0, 0), end]),
            ("formats in a Word document", [ready, docx, formats, end]), ("a part of a plain text", [ready, text, Block(8, new byte[45]), end]),
            ("an empty cell with a value", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, (byte)'1', 0, 0, 0, 0, 0, 0, 0, 0]), end]),
            ("a text cell that is shown otherwise", [ready, book, formats, sheetSection, Row([1, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, (byte)'x']), end]),
        ];
        return new(good, [.. wrong.Select(w => new Bad(w.Why, Convert.ToHexStringLower(w.Blocks.SelectMany(b => b).ToArray())))]);
    }

    [Fact]
    public void Cases_are_those_of_the_reader()
    {
        var made = JsonSerializer.Serialize(Make(), Style) + "\n";
        if (Environment.GetEnvironmentVariable("FAST_WRITE_CASES") is { } file) File.WriteAllText(file, made);
        else Assert.Equal(made, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cases", "answers.json")));
    }

    [Fact]
    public void Wrong_answers_are_refused()
    {
        foreach (var (why, answer) in Make().Bad)
        {
            var bytes = Convert.FromHexString(answer);
            Assert.True(Refused(bytes, 0), why);
        }
        foreach (var good in Make().Good.Select(g => Convert.FromHexString(g.Answer)))
        {
            Assert.True(Refused(good, null) && Refused(good, 1));
            for (var length = 0; length < good.Length; length++) Assert.True(Refused(good[..length], 0));
        }

        static bool Refused(byte[] answer, uint? code)
        {
            try { _ = DocumentAnswer.Read(answer, Purpose.Show, code).Count(); }
            catch (WrongAnswerException) { return true; }
            return false;
        }
    }

    [Theory]
    [InlineData(1u, 1u)]
    [InlineData(1_048_576u, 16_384u)]
    public void A_place_at_the_edge_of_a_sheet_is_accepted(uint row, uint column)
    {
        byte[] answer = [.. Block(1, 1), .. Block(2, 3, 0, 0), .. Block(7, 1, 0, 0, 0, 0, 0, 0, 0), .. Block(3, 8, 0, 0, 0, 0, 0), .. Row([1, 0, 0, 0, .. WithFormula(row, column)]), .. Block(10, 1, 0, 0, 0, 0)];
        var cell = Assert.Single(Assert.Single(DocumentAnswer.Read(answer, Purpose.Show, 0).OfType<SheetRowBlock>()).Cells);
        Assert.Equal(((int)row, (int)column), cell.TakenFrom);
    }

    [Fact]
    public void Each_sheet_counts_its_rows_from_the_start()
    {
        byte[] sheet = Block(3, 8, 0, 0, 0, 0, 0), comments = Block(3, 6, 0, 0, 0, 0, 0), row = Row([0, 0, 0, 0]);
        byte[] answer = [.. Block(1, 1), .. Block(2, 3, 0, 0), .. sheet, .. row, .. comments, .. Block(4, 0, 0, 0, 0, 0, 0, 0), .. sheet, .. row, .. Block(10, 1, 0, 0, 0, 0)];
        Assert.Equal(2, DocumentAnswer.Read(answer, Purpose.Show, 0).OfType<SheetRowBlock>().Count());
    }

    /// <summary>As `only_cells_come_from_a_workbook_alone` in Rust.</summary>
    [Fact]
    public void Only_cells_come_from_a_workbook_alone()
    {
        byte[] book = Block(2, 3, 0, 0), end = Block(10, 1, 0, 0, 0, 0);
        static bool Right(params byte[][] blocks)
        {
            try { _ = DocumentAnswer.Read([.. Block(1, 1), .. blocks.SelectMany(b => b)], Purpose.OnlyCells, 0).Count(); }
            catch (WrongAnswerException) { return false; }
            return true;
        }
        Assert.True(Right(book, Block(9, 5, 0, 0, 0, 0), end));
        Assert.False(Right(Block(2, 2, 0, 0), end));
        Assert.False(Right(Block(2, 1, 1, 0), end));
        Assert.False(Right(Block(2, 4, 0, 0), end));
        Assert.False(Right(book, Block(8, new byte[45]), end));
        foreach (var kind in (byte[])[1, 2, 3]) Assert.False(Right(book, Block(9, kind, 0, 0, 0, 0), end));
    }

    [Fact]
    public void The_blocks_of_bytes_can_be_gone_through_again()
    {
        byte[] answer = [.. Block(1, 1), .. Block(2, 1, 1, 0), .. Block(10, 1, 0, 0, 0, 0)];
        var blocks = DocumentAnswer.Read(answer, Purpose.Show, 0);
        Assert.Equal(blocks.ToArray(), blocks.ToArray());
    }

    [Fact]
    public void A_question() => Assert.Equal([1, 2, 4, 0, 2, 0, 0, 0, (byte)'a', (byte)'b'], DocumentAnswer.Question("ab"u8, Purpose.OnlyCells, TextEncoding.Big5));

    /// <summary>The reader stops at the limits, but it may have been taken over. All limits: `more_than_the_limits` in Rust.</summary>
    [Fact]
    public void More_than_the_limits()
    {
        Assert.True(IsRight(Notes(3_000_000), Purpose.Show));
        // The most there is: the blocks of the limit and the last two.
        Assert.True(IsRight(Notes(3_000_001), Purpose.Show));
        Assert.False(IsRight(Notes(3_000_002), Purpose.Show));
        Assert.True(IsRight(Notes(3_000_002), Purpose.OnlyCells));
        Assert.True(IsRight(Notes(9, 10_000_000), Purpose.Show));
        Assert.False(IsRight(Notes(10, 10_000_000), Purpose.Show));
        Assert.True(IsRight(Notes(10, 10_000_000), Purpose.OnlyCells));
        Assert.True(IsRight(Table(16_384), Purpose.Show));
        Assert.False(IsRight(Table(16_385), Purpose.Show));
        Assert.True(IsRight(Sheet(122), Purpose.Show));
        Assert.False(IsRight(Sheet(123), Purpose.Show));
        Assert.True(IsRight(Sheet(123), Purpose.OnlyCells));
        // To the cell and to the byte.
        Assert.True(IsRight(Sheet(122, 2_000_000 - 122 * 16_384), Purpose.Show));
        Assert.False(IsRight(Sheet(122, 2_000_001 - 122 * 16_384), Purpose.Show));
        Assert.True(IsRight(Exactly(100_000_100), Purpose.Show));
        Assert.False(IsRight(Exactly(100_000_101), Purpose.Show));

        static bool IsRight(MemoryStream answer, Purpose purpose)
        {
            Add(answer, 10, [0, 4, 0, 0, 0]);
            answer.Position = 0;
            try { return DocumentAnswer.Read(answer, purpose, () => 0).Last() is EndBlock; }
            catch (WrongAnswerException) { return false; }
        }

        static MemoryStream Start()
        {
            var answer = new MemoryStream();
            Add(answer, 1, [1]);
            Add(answer, 2, [3, 0, 0]);
            return answer;
        }

        static void Add(MemoryStream answer, byte type, byte[] content)
        {
            answer.WriteByte(type);
            answer.Write(BitConverter.GetBytes(content.Length));
            answer.Write(content);
        }

        // The document is the first block, and for the long ones it does not matter.
        static MemoryStream Notes(int blocks, int length = 0)
        {
            var answer = Start();
            byte[] note = [5, .. BitConverter.GetBytes(length), .. new byte[length]];
            for (var i = length == 0 ? 1 : 0; i < blocks; i++) Add(answer, 9, note);
            return answer;
        }

        static MemoryStream Table(int cells)
        {
            var answer = Start();
            Add(answer, 5, [0, .. BitConverter.GetBytes(cells), .. new byte[4 * cells]]);
            return answer;
        }

        // Notes that fill the answer to so many bytes, the ready and the end included.
        static MemoryStream Exactly(int bytes)
        {
            var answer = Start();
            // Five bytes before each block and five in a note; the end still to come takes ten.
            for (var left = bytes - 10 - (int)answer.Length; left > 0;)
            {
                var length = left > 20_000_000 ? 10_000_000 : left - 10;
                Add(answer, 9, [5, .. BitConverter.GetBytes(length), .. new byte[length]]);
                left -= length + 10;
            }
            return answer;
        }

        static MemoryStream Sheet(int rows, int more = 0)
        {
            var answer = Start();
            Add(answer, 7, [1, 0, 0, 0, 0, 0, 0, 0]);
            Add(answer, 3, [8, 0, 0, 0, 0, 0]);
            byte[] cells = [.. Enumerable.Range(1, 16_384).SelectMany(c => (byte[])[.. BitConverter.GetBytes(c), .. new byte[18]])];
            for (var row = 1; row <= rows; row++) Add(answer, 6, [.. BitConverter.GetBytes(row), 0, .. BitConverter.GetBytes(16_384), .. cells]);
            if (more > 0) Add(answer, 6, [.. BitConverter.GetBytes(rows + 1), 0, .. BitConverter.GetBytes(more), .. cells[..(22 * more)]]);
            return answer;
        }
    }
}
