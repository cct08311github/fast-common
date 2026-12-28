using System.Buffers.Binary;
using System.Text;

namespace Fast.Read;

/// <summary>The answer does not follow SPEC.md. Nothing that came before may be used to call two documents equal.</summary>
public sealed class WrongAnswerException() : Exception("The answer of the reader does not follow its format.");

/// <summary>What a program sends to FastRead, and what comes back.</summary>
public static class DocumentAnswer
{
    public const int MostInput = 200_000_000;
    /// <summary>What may come although a limit was reached: how it ended.</summary>
    private const int LastBytes = 100, LastBlocks = 2;
    private const int HeadLength = 8, BlockHead = 5, LongestBlock = 32 << 20, HashLength = 32;

    /// <summary>The input for one document.</summary>
    public static byte[] Question(ReadOnlySpan<byte> document, Purpose purpose, TextEncoding encoding = TextEncoding.None)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(document.Length, MostInput, nameof(document));
        var input = new byte[HeadLength + document.Length];
        (input[0], input[1], input[2]) = (1, (byte)purpose, (byte)encoding);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4), document.Length);
        document.CopyTo(input.AsSpan(HeadLength));
        return input;
    }

    /// <summary>An answer that is there as a whole.</summary>
    /// <param name="purpose">That of the question, which sets the limits.</param>
    /// <param name="exitCode">That of the reader, or null when it was ended.</param>
    /// <exception cref="WrongAnswerException">At once or while going through the blocks.</exception>
    public static IEnumerable<Block> Read(byte[] answer, Purpose purpose, uint? exitCode)
    {
        // A stream of its own each time the blocks are gone through.
        foreach (var block in Read(new MemoryStream(answer, false), purpose, () => exitCode)) yield return block;
    }

    /// <summary>
    /// The blocks after "ready", each as soon as it has arrived. Read them to the end: only then is it known that the whole
    /// answer is right. No more than one block is kept here, so an answer may be larger than the memory.
    /// </summary>
    /// <param name="purpose">That of the question, which sets the limits.</param>
    /// <param name="exitCode">That of the reader, or null when it was ended. Asked for once, after the last block.</param>
    /// <exception cref="WrongAnswerException">While going through the blocks.</exception>
    /// <exception cref="IOException">The output cannot be read.</exception>
    public static IEnumerable<Block> Read(Stream answer, Purpose purpose, Func<uint?> exitCode)
    {
        var limits = AnswerLimits.Of(purpose);
        var (buffer, formats, left) = (new byte[64 * 1024], 0, limits.Bytes + LastBytes);
        var (blocks, cells) = (0, 0);
        if (Next(answer, ref buffer, ref left, formats) is not null) throw new WrongAnswerException();
        Block? before = null;
        DocumentBlock? document = null;
        // The number of the last row while in a sheet, and whether there has been one.
        int? sheet = null;
        var sheets = false;
        while (true)
        {
            var block = Next(answer, ref buffer, ref left, formats) ?? throw new WrongAnswerException();
            if (++blocks > limits.Blocks + LastBlocks || (block is SheetRowBlock row && (cells += row.Cells.Count) > limits.Cells)) throw new WrongAnswerException();
            var right = block switch
            {
                RefusedBlock => true,
                EndBlock end => Ends(end, before) && answer.ReadByte() < 0 && exitCode() == 0,
                DocumentBlock one => before is null && Fits(one, purpose),
                _ => before is not (null or RefusedBlock),
            };
            right &= block switch
            {
                SheetRowBlock cellsOf => cellsOf.Number > sheet,
                ParagraphBlock or TableRowBlock => sheet is null,
                FormatsBlock => !sheets && document?.Kind == DocumentKind.Workbook,
                SectionBlock of => document is not null && Has(document.Kind, of.Kind),
                PartBlock => purpose == Purpose.Show && document?.Kind != DocumentKind.Text,
                NoteBlock note => purpose == Purpose.Show || note.Kind is not (NoteKind.Outside or NoteKind.Macros or NoteKind.Embedded),
                _ => true,
            };
            if (block is SheetRowBlock at) sheet = at.Number;
            else if (block is SectionBlock section)
            {
                sheet = section.Kind == SectionKind.Sheet ? 0 : null;
                sheets |= sheet is not null;
            }
            // A reader that refuses says so and ends.
            if (!right || (before is RefusedBlock && block is not EndBlock)) throw new WrongAnswerException();
            if (block is FormatsBlock list) formats = list.Formats.Count;
            if (block is DocumentBlock kind) document = kind;
            before = block;
            yield return block;
            if (block is EndBlock) yield break;
        }
    }

    /// <summary>
    /// After a refusal nothing is said to be left out. Otherwise the answer is complete exactly when no limit was reached,
    /// which only a document can be.
    /// </summary>
    private static bool Ends(EndBlock end, Block? before) =>
        before is RefusedBlock ? !end.Complete && end.Reached == Reached.None
        : end.Complete ? before is not null && end.Reached == Reached.None
        : end.Reached != Reached.None;

    /// <summary>A plain text has an encoding and may have its two marks, only a workbook counts from 1904.</summary>
    private static bool Fits(DocumentBlock document, Purpose purpose)
    {
        var (kind, encoding, marks) = document;
        if (purpose == Purpose.OnlyCells && kind != DocumentKind.Workbook) return false;
        if (kind == DocumentKind.Text) return encoding != TextEncoding.None && marks is DocumentMarks.None or DocumentMarks.ByteOrderMark or DocumentMarks.Guessed;
        return encoding == TextEncoding.None && (marks == DocumentMarks.None || kind == DocumentKind.Workbook && marks == DocumentMarks.From1904);
    }

    private static bool Has(DocumentKind document, SectionKind section) => document switch
    {
        DocumentKind.Text => section == SectionKind.Body,
        DocumentKind.Word => section is >= SectionKind.Body and <= SectionKind.TextBox,
        DocumentKind.Workbook => section is SectionKind.Sheet or SectionKind.Comments,
        _ => section is SectionKind.Slide or SectionKind.SlideNotes or SectionKind.Comments,
    };

    /// <summary>Null for "ready".</summary>
    private static Block? Next(Stream answer, ref byte[] buffer, ref long left, int formats)
    {
        var head = Fill(answer, buffer.AsSpan(0, BlockHead));
        var (type, claimed) = (head[0], BinaryPrimitives.ReadUInt32LittleEndian(head[1..]));
        if (claimed > LongestBlock || (left -= BlockHead + claimed) < 0) throw new WrongAnswerException();
        var length = (int)claimed;
        // Room is made for what has arrived, not for what is claimed.
        for (var there = 0; there < length;)
        {
            if (there == buffer.Length) Array.Resize(ref buffer, Math.Min(buffer.Length * 4, LongestBlock));
            there += Fill(answer, buffer.AsSpan(there, Math.Min(length, buffer.Length) - there)).Length;
        }
        var content = new Content(buffer.AsSpan(0, length));
        var block = Make(type, ref content, formats);
        return content.IsEmpty ? block : throw new WrongAnswerException();
    }

    private static ReadOnlySpan<byte> Fill(Stream answer, Span<byte> target) =>
        answer.ReadAtLeast(target, target.Length, throwOnEndOfStream: false) == target.Length ? target : throw new WrongAnswerException();

    private static Block? Make(byte type, ref Content c, int formats)
    {
        switch (type)
        {
            case 1: return c.Byte(1) == 1 ? null : throw new WrongAnswerException();
            case 2: return new DocumentBlock((DocumentKind)c.Byte(4, 1), (TextEncoding)c.Byte(5), (DocumentMarks)c.Byte(7));
            case 3: return new SectionBlock((SectionKind)c.Byte(10, 1), (SectionMarks)c.Byte(2), c.Text());
            case 4: return new ParagraphBlock(c.Byte(9), c.Byte(9), (LineEnd)c.Byte(3), c.Runs());
            case 5:
                var first = c.Byte(1) == 1;
                var cells = new IReadOnlyList<Run>[c.Count(4, AnswerLimits.Columns)];
                for (var i = 0; i < cells.Length; i++) cells[i] = c.Runs();
                return new TableRowBlock(first, cells);
            case 6:
                var (number, hidden) = (c.Number(1_048_576, 1), c.Byte(1) == 1);
                var row = new Cell[c.Count(22, AnswerLimits.Columns)];
                var before = 0;
                for (var i = 0; i < row.Length; i++)
                {
                    var (column, kind, marks) = (c.Number(AnswerLimits.Columns, before + 1), (CellKind)c.Byte(5), (CellMarks)c.Byte(3));
                    var (format, value, formula, shown) = (c.Number(int.MaxValue), c.Text(), c.Text(), c.Text());
                    // Only a number and a yes or no are shown another way, and an empty cell has nothing.
                    if (kind == CellKind.Empty && value.Length > 0 || shown.Length > 0 && kind is not (CellKind.Number or CellKind.Truth)) throw new WrongAnswerException();
                    row[i] = new(column, kind, marks, format, value, formula, shown, marks.HasFlag(CellMarks.SharedFormula) ? c.Place(formula) : null);
                    if (row[i].Format >= formats) throw new WrongAnswerException();
                    before = row[i].Column;
                }
                return new SheetRowBlock(number, hidden, row);
            case 7:
                var list = new string[c.Count(4)];
                for (var i = 0; i < list.Length; i++) list[i] = c.Text();
                return new FormatsBlock(list);
            case 8: return new PartBlock(c.Byte(1) == 1, c.Long(), Convert.ToHexStringLower(c.Take(HashLength)), c.Text());
            case 9: return new NoteBlock((NoteKind)c.Byte(7, 1), c.Text());
            case 10: return new EndBlock(c.Byte(1) == 1, (Reached)c.Number(31));
            case 11: return new RefusedBlock((Refusal)c.Byte(4, 1));
            default: throw new WrongAnswerException();
        }
    }

    /// <summary>What is left of one block. Every number is checked against its range before it is used.</summary>
    private ref struct Content(ReadOnlySpan<byte> rest)
    {
        private static readonly UTF8Encoding Strict = new(false, true);
        private ReadOnlySpan<byte> _rest = rest;

        public readonly bool IsEmpty => _rest.IsEmpty;

        public ReadOnlySpan<byte> Take(int count)
        {
            if (count > _rest.Length) throw new WrongAnswerException();
            var taken = _rest[..count];
            _rest = _rest[count..];
            return taken;
        }

        public byte Byte(int most, int least = 0) => Take(1)[0] is var value && value >= least && value <= most ? value : throw new WrongAnswerException();

        public int Number(int most, int least = 0) =>
            BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) is var value && value >= least && value <= most ? (int)value : throw new WrongAnswerException();

        /// <summary>Where a formula is taken from. 0 and 0 say that nobody can tell; only then there is no formula.</summary>
        public (int Row, int Column)? Place(string formula)
        {
            var (row, column) = (Number(1_048_576), Number(AnswerLimits.Columns));
            if (row > 0 && column > 0 && formula.Length > 0) return (row, column);
            return row == 0 && column == 0 && formula.Length == 0 ? null : throw new WrongAnswerException();
        }

        public long Long() => BinaryPrimitives.ReadInt64LittleEndian(Take(8)) is >= 0 and var value ? value : throw new WrongAnswerException();

        /// <summary>The number of entries that follow, each of which needs some bytes. So no more room is made than was sent.</summary>
        public int Count(int bytesEach, int most = int.MaxValue) => Number(_rest.Length < 4 ? 0 : Math.Min((_rest.Length - 4) / bytesEach, most));

        public string Text()
        {
            var bytes = Take(Number(int.MaxValue));
            try { return Strict.GetString(bytes); }
            catch (DecoderFallbackException) { throw new WrongAnswerException(); }
        }

        public Run[] Runs()
        {
            var count = Count(6);
            var runs = count == 0 ? [] : new Run[count];
            for (var i = 0; i < runs.Length; i++)
            {
                var marks = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
                runs[i] = marks <= 127 ? new((RunMarks)marks, Text()) : throw new WrongAnswerException();
            }
            return runs;
        }
    }
}
