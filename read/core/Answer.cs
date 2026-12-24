using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Fast.Read;

internal enum DocumentKind : byte { Text = 1, Word = 2, Workbook = 3, Slides = 4 }

internal enum SectionKind : byte { Body = 1, Header, Footer, Footnotes, Endnotes, Comments, TextBox, Sheet, Slide, SlideNotes }

internal enum NoteKind : byte { Outside = 1, Macros, Embedded, Joined, Name }

[Flags]
internal enum RunMarks : ushort { None = 0, Inserted = 1, Deleted = 2, Hidden = 4, FieldCode = 8, LinkTarget = 16, Unreadable = 32, Reference = 64 }

internal enum CellKind : byte { Empty, Number, Text, Truth, Error, Date }

internal readonly record struct Run(RunMarks Marks, string Text);

internal readonly record struct Cell(int Column, CellKind Kind, byte Marks, int Format, ReadOnlyMemory<byte> Value, string Formula, string Shown);

/// <summary>Writes the blocks of section 2 and keeps to the limits of section 5.</summary>
internal sealed class Answer(Stream output, Limits limits)
{
    private const int Longest = 32 << 20;

    private readonly ArrayBufferWriter<byte> _block = new(64 * 1024);
    private long _written;
    private int _blocks;

    /// <summary>Limits that did not stop the reading, such as a text that was cut.</summary>
    public Reached Reached { get; private set; }

    public void Ready() => Block(1, () => Byte(1));

    public void Document(DocumentKind kind, byte encoding = 0, byte marks = 0) => Block(2, () => Bytes([(byte)kind, encoding, marks]));

    public void Section(SectionKind kind, string name, byte marks = 0) => Block(3, () =>
    {
        Bytes([(byte)kind, marks]);
        Text(name);
    });

    public void Paragraph(List<Run> runs, byte level = 0, byte depth = 0, byte lineEnd = 0) => Block(4, () =>
    {
        Bytes([level, depth, lineEnd]);
        Runs(runs);
    });

    public void TableRow(List<List<Run>> cells, bool first) => Block(5, () =>
    {
        Byte(first ? (byte)1 : (byte)0);
        Number((uint)cells.Count);
        cells.ForEach(Runs);
    });

    public void SheetRow(int number, bool hidden, List<Cell> cells) => Block(6, () =>
    {
        Number((uint)number);
        Byte(hidden ? (byte)1 : (byte)0);
        Number((uint)cells.Count);
        foreach (var cell in cells)
        {
            Number((uint)cell.Column);
            Bytes([(byte)cell.Kind, cell.Marks]);
            Number((uint)cell.Format);
            Text(cell.Value.Span);
            Text(cell.Formula);
            Text(cell.Shown);
        }
    });

    public void Formats(IReadOnlyList<string> formats) => Block(7, () =>
    {
        Number((uint)formats.Count);
        foreach (var format in formats) Text(format);
    });

    public void Part(string name, bool read, long size, byte[] hash) => Block(8, () =>
    {
        Byte(read ? (byte)1 : (byte)0);
        BinaryPrimitives.WriteInt64LittleEndian(_block.GetSpan(8), size);
        _block.Advance(8);
        Bytes(hash);
        Text(name);
    });

    public void Note(NoteKind kind, string text) => Block(9, () =>
    {
        Byte((byte)kind);
        Text(text);
    });

    public void End(bool complete, Reached reached) => Block(10, () =>
    {
        Byte(complete ? (byte)1 : (byte)0);
        Number((uint)reached);
    }, isLast: true);

    public void Refused(Refusal reason) => Block(11, () => Byte((byte)reason), isLast: true);

    /// <summary>The last blocks are written even when a limit has been reached.</summary>
    private void Block(byte type, Action content, bool isLast = false)
    {
        if (!isLast && ++_blocks > limits.Blocks) throw new ReachedException(Reached.Blocks);
        _block.ResetWrittenCount();
        content();
        if (!isLast && (_block.WrittenCount > Longest || _written + _block.WrittenCount > limits.Answer)) throw new ReachedException(Reached.Answer);
        Span<byte> head = stackalloc byte[5];
        head[0] = type;
        BinaryPrimitives.WriteInt32LittleEndian(head[1..], _block.WrittenCount);
        output.Write(head);
        output.Write(_block.WrittenSpan);
        _written += head.Length + _block.WrittenCount;
    }

    private void Byte(byte value) => Bytes([value]);

    /// <summary>Stops while a block grows, not after: many cells can point to the same long text.</summary>
    private void Bytes(ReadOnlySpan<byte> bytes)
    {
        if (_block.WrittenCount + (long)bytes.Length > Longest) throw new ReachedException(Reached.Answer);
        _block.Write(bytes);
    }

    private void Number(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_block.GetSpan(4), value);
        _block.Advance(4);
    }

    private void Runs(List<Run> runs)
    {
        Number((uint)runs.Count);
        foreach (var (marks, text) in runs)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_block.GetSpan(2), (ushort)marks);
            _block.Advance(2);
            Text(text);
        }
    }

    private void Text(string text)
    {
        if (text.Length > Limits.TextLength)
        {
            // Not in the middle of a surrogate pair.
            text = text[..(char.IsHighSurrogate(text[Limits.TextLength - 1]) ? Limits.TextLength - 1 : Limits.TextLength)];
            Reached |= Reached.Text;
        }
        Text(Encoding.UTF8.GetBytes(text));
    }

    private void Text(ReadOnlySpan<byte> text)
    {
        Number((uint)text.Length);
        Bytes(text);
    }
}
