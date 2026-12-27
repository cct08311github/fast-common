using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Fast.Page;

/// <summary>One document, from the first question to the end of the input. PDFium runs on this thread only.</summary>
internal sealed unsafe class Session(Stream input, Stream output)
{
    private const int Block = 64 * 1024, MostBlocks = 1024;
    private static Session? _current;

    private readonly Dictionary<long, byte[]> _blocks = [];
    private readonly byte[] _numbers = new byte[64];
    private long _length;
    private nint _document;
    private byte[] _pixels = [];

    public void Run()
    {
        _current = this;
        Pdfium.Load();
        Pdfium.FPDF_InitLibrary();
        while (input.ReadByte() is >= 0 and var kind)
        {
            switch ((Ask)kind)
            {
                case Ask.Open when _document == 0: Open(); break;
                case Ask.Draw when _document != 0: Draw(); break;
                default: throw new InvalidDataException();
            }
            output.Flush();
        }
    }

    private void Open()
    {
        _length = BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        var secret = new byte[BinaryPrimitives.ReadUInt16LittleEndian(Take(2))];
        input.ReadExactly(secret);
        if (_length is < 1 or > uint.MaxValue)
        {
            Fail(PageFailure.Damaged);
            return;
        }
        // PDFium keeps a pointer to it as long as the document is open, which is until this program ends.
        var access = (FileAccessStruct*)NativeMemory.Alloc((nuint)sizeof(FileAccessStruct));
        *access = new() { Length = new((nuint)_length), GetBlock = &GetBlock };
        _document = Pdfium.FPDF_LoadCustomDocument(access, secret.Length == 0 ? null : Encoding.UTF8.GetString(secret));
        if (_document == 0)
        {
            Fail(Pdfium.FPDF_GetLastError().Value switch { 4 => PageFailure.Password, 5 => PageFailure.Locked, _ => PageFailure.Damaged });
            return;
        }
        var size = stackalloc float[2];
        var count = Pdfium.FPDF_GetPageCount(_document);
        if (count < 1 || Pdfium.FPDF_GetPageSizeByIndexF(_document, 0, size) == 0)
        {
            Fail(PageFailure.Damaged);
            return;
        }
        var answer = _numbers.AsSpan(0, 13);
        answer[0] = (byte)Say.Answer;
        BinaryPrimitives.WriteInt32LittleEndian(answer[1..], count);
        BinaryPrimitives.WriteSingleLittleEndian(answer[5..], size[0]);
        BinaryPrimitives.WriteSingleLittleEndian(answer[9..], size[1]);
        output.Write(answer);
    }

    private void Draw()
    {
        var numbers = Take(29);
        var (page, x, y, width, height, all, down) = (Number(numbers, 0), Number(numbers, 1), Number(numbers, 2), Number(numbers, 3), Number(numbers, 4), Number(numbers, 5), Number(numbers, 6));
        var turns = numbers[28] & 3;
        var size = checked(width * height * 4);
        if (_pixels.Length < size) _pixels = GC.AllocateUninitializedArray<byte>(size, pinned: true);
        var loaded = Pdfium.FPDF_LoadPage(_document, page);
        if (loaded == 0)
        {
            Fail(PageFailure.Page);
            return;
        }
        fixed (byte* pixels = _pixels)
        {
            var bitmap = Pdfium.FPDFBitmap_CreateEx(width, height, Pdfium.Bgrx, pixels, width * 4);
            _ = Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            Pdfium.FPDF_RenderPageBitmap(bitmap, loaded, -x, -y, all, down, turns, Pdfium.Annotations);
            Pdfium.FPDFBitmap_Destroy(bitmap);
        }
        Pdfium.FPDF_ClosePage(loaded);
        output.WriteByte((byte)Say.Answer);
        output.Write(_pixels.AsSpan(0, size));

        static int Number(ReadOnlySpan<byte> numbers, int index) => BinaryPrimitives.ReadInt32LittleEndian(numbers[(index * 4)..]);
    }

    private void Fail(PageFailure failure) => output.Write([(byte)Say.Failure, (byte)failure]);

    private ReadOnlySpan<byte> Take(int count)
    {
        input.ReadExactly(_numbers, 0, count);
        return _numbers.AsSpan(0, count);
    }

    private void Read(long at, Span<byte> target)
    {
        while (target.Length > 0)
        {
            var (start, offset) = (at / Block * Block, (int)(at % Block));
            var part = Fetch(start).AsSpan(offset);
            if (part.Length > target.Length) part = part[..target.Length];
            part.CopyTo(target);
            target = target[part.Length..];
            at += part.Length;
        }
    }

    private byte[] Fetch(long start)
    {
        if (_blocks.TryGetValue(start, out var block)) return block;
        if (_blocks.Count == MostBlocks) _blocks.Clear();
        block = new byte[(int)Math.Min(Block, _length - start)];
        var ask = _numbers.AsSpan(0, 13);
        ask[0] = (byte)Say.BytesPlease;
        BinaryPrimitives.WriteInt64LittleEndian(ask[1..], start);
        BinaryPrimitives.WriteInt32LittleEndian(ask[9..], block.Length);
        output.Write(ask);
        output.Flush();
        if (input.ReadByte() != 1) throw new IOException();
        input.ReadExactly(block);
        return _blocks[start] = block;
    }

    /// <summary>An exception must not go through PDFium.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBlock(void* _, CULong at, byte* target, CULong count)
    {
        try
        {
            _current!.Read((long)at.Value, new(target, checked((int)count.Value)));
            return 1;
        }
        catch (Exception) { return 0; }
    }
}
