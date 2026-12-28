using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Fast.Page;

/// <summary>One document, from the first question to the end of the input. PDFium runs on this thread only.</summary>
internal sealed unsafe class Session(Stream input, Stream output)
{
    private const int Block = 64 * 1024, MostBlocks = 1024;
    private const uint Collection = 0x74746366; // "ttcf" as PDFium writes it; Windows has it the other way round.
    private static readonly TimeSpan BetweenQuestions = TimeSpan.FromMilliseconds(10);
    private static Session? _current;

    private readonly Dictionary<long, byte[]> _blocks = [];
    private readonly byte[] _numbers = new byte[64];
    private long _length;
    private nint _document;
    // The page that was drawn last stays: it is mostly the next one as well, in parts or in another size.
    private nint _page;
    private int _pageNumber;
    private byte[] _pixels = [];
    private long _asked;
    // The other side no longer wants the page. It takes any question after that as a breach and ends this program.
    private bool _unwanted;
    // Something that PDFium asked for did not come. It goes on without it, so what it makes then lacks something.
    private bool _missing;
    // PDFium keeps in the document what it made without it, a font for one, so the document is loaded anew for the next page.
    private bool _stale;
    private FileAccessStruct* _access;
    private string? _password;
    // The font that was found last. PDFium takes what it needs of a font before it looks for another one.
    private int _font, _fontLength, _fontStart;

    public void Run()
    {
        _current = this;
        Pdfium.Load();
        Pdfium.FPDF_InitLibrary();
        // PDFium keeps a pointer to it. Without it, PDFium would look for fonts in Windows, which the container does not let it.
        var fonts = (FontInfoStruct*)NativeMemory.AllocZeroed((nuint)sizeof(FontInfoStruct));
        *fonts = new() { Version = 1, MapFont = &MapFont, GetFontData = &GetFontData, DeleteFont = &DeleteFont };
        Pdfium.FPDF_SetSystemFontInfo(fonts);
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
        _missing = false;
        // What an earlier attempt did not get says nothing about the document that is loaded now.
        _stale = false;
        _length = BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        var secret = new byte[BinaryPrimitives.ReadUInt16LittleEndian(Take(2))];
        input.ReadExactly(secret);
        if (_length is < 1 or > uint.MaxValue)
        {
            Fail(_length < 1 ? PageFailure.Damaged : PageFailure.TooLarge);
            return;
        }
        // PDFium keeps a pointer to it as long as the document is open, which is until this program ends.
        var access = (FileAccessStruct*)NativeMemory.Alloc((nuint)sizeof(FileAccessStruct));
        *access = new() { Length = new((nuint)_length), GetBlock = &GetBlock };
        _access = access;
        _password = secret.Length == 0 ? null : Encoding.UTF8.GetString(secret);
        _document = Load();
        if (_document == 0)
        {
            // In Windows this is the error of the thread, which any call to Windows can change.
            var error = Pdfium.FPDF_GetLastError().Value;
            NativeMemory.Free(access);
            Fail(_missing ? PageFailure.Damaged : error switch { 4 => PageFailure.Password, 5 => PageFailure.Locked, _ => PageFailure.Damaged });
            return;
        }
        var size = stackalloc float[2];
        var count = Pdfium.FPDF_GetPageCount(_document);
        if (count is < 1 or > PageTalk.MostPages || Pdfium.FPDF_GetPageSizeByIndexF(_document, 0, size) == 0 || !(size[0] is > 0 and <= PageTalk.MostPoints) || !(size[1] is > 0 and <= PageTalk.MostPoints) || _missing)
        {
            Pdfium.FPDF_CloseDocument(_document);
            NativeMemory.Free(access);
            _document = 0;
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
        // Loading the next page asks for its data already.
        _unwanted = false;
        _missing = false;
        var numbers = Take(29);
        var (page, x, y, width, height, all, down) = (Number(numbers, 0), Number(numbers, 1), Number(numbers, 2), Number(numbers, 3), Number(numbers, 4), Number(numbers, 5), Number(numbers, 6));
        var turns = numbers[28] & 3;
        // The other side keeps to this as well.
        if (width is < 1 or > PageTalk.MostSide || height is < 1 or > PageTalk.MostSide || (long)width * height > PageTalk.MostPixels) throw new InvalidDataException();
        var size = width * height * 4;
        if (_pixels.Length < size)
        {
            // The old ones can go before there are new ones.
            _pixels = [];
            _pixels = GC.AllocateUninitializedArray<byte>(size, pinned: true);
        }
        if (_stale)
        {
            // Loading may miss something again, which marks the new one.
            _stale = false;
            var anew = Load();
            if (anew == 0)
            {
                _stale = true;
                Fail(PageFailure.Page);
                return;
            }
            if (_page != 0) Pdfium.FPDF_ClosePage(_page);
            Pdfium.FPDF_CloseDocument(_document);
            (_document, _page) = (anew, 0);
        }
        if (_page == 0 || _pageNumber != page)
        {
            if (_page != 0) Pdfium.FPDF_ClosePage(_page);
            (_page, _pageNumber) = (Pdfium.FPDF_LoadPage(_document, page), page);
        }
        if (_page == 0)
        {
            Fail(PageFailure.Page);
            return;
        }
        _asked = Stopwatch.GetTimestamp();
        var pause = new PauseStruct { Version = 1, NeedToPauseNow = &NeedToPauseNow };
        int state;
        fixed (byte* pixels = _pixels)
        {
            var bitmap = Pdfium.FPDFBitmap_CreateEx(width, height, Pdfium.Bgrx, pixels, width * 4);
            _ = Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            state = Pdfium.FPDF_RenderPageBitmap_Start(bitmap, _page, -x, -y, all, down, turns, Pdfium.Annotations, &pause);
            Pdfium.FPDF_RenderPage_Close(_page);
            Pdfium.FPDFBitmap_Destroy(bitmap);
        }
        // It pauses only when the other side no longer wants the page. What could not be read, or was not asked for any more
        // then, is missing in the page that PDFium holds, so the page does not stay.
        if (state != Pdfium.Drawn || _missing || _unwanted || _stale)
        {
            Pdfium.FPDF_ClosePage(_page);
            _page = 0;
            Fail(state == Pdfium.Paused || _unwanted ? PageFailure.Stopped : PageFailure.Page);
            return;
        }
        output.WriteByte((byte)Say.Answer);
        output.Write(_pixels.AsSpan(0, size));

        static int Number(ReadOnlySpan<byte> numbers, int index) => BinaryPrimitives.ReadInt32LittleEndian(numbers[(index * 4)..]);
    }

    private nint Load() => Pdfium.FPDF_LoadCustomDocument(_access, _password);

    private void Fail(PageFailure failure) => output.Write([(byte)Say.Failure, (byte)failure]);

    private ReadOnlySpan<byte> Take(int count)
    {
        input.ReadExactly(_numbers, 0, count);
        return _numbers.AsSpan(0, count);
    }

    private void Read(long at, Span<byte> target)
    {
        // Past the end there is nothing to ask for, and the loop would not come to one.
        if (at < 0 || target.Length > _length - at) throw new IOException();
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
        if (_unwanted) throw new IOException();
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

    // PDFium calls these. An exception must not go through it.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBlock(void* _, CULong at, byte* target, CULong count)
    {
        try
        {
            _current!.Read((long)at.Value, new(target, checked((int)count.Value)));
            return 1;
        }
        catch (Exception)
        {
            _current!.Missed();
            return 0;
        }
    }

    /// <summary>Nothing is asked for once the page is unwanted, and that alone is not a failure of the document.</summary>
    private void Missed()
    {
        _stale = true;
        _missing |= !_unwanted;
    }

    /// <summary>Asks for a font of this name or one that can take its place. The number of the font, or 0 when there is none.</summary>
    private int FindFont(int weight, bool italic, int charset, int pitch, ReadOnlySpan<byte> name)
    {
        if (_unwanted)
        {
            _stale = true;
            return 0;
        }
        if (name.Length > byte.MaxValue) name = name[..byte.MaxValue];
        var ask = _numbers.AsSpan(0, 15);
        ask[0] = (byte)Say.FontPlease;
        BinaryPrimitives.WriteInt32LittleEndian(ask[1..], weight);
        ask[5] = italic ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(ask[6..], charset);
        BinaryPrimitives.WriteInt32LittleEndian(ask[10..], pitch);
        ask[14] = (byte)name.Length;
        output.Write(ask);
        output.Write(name);
        output.Flush();
        if (input.ReadByte() != 1) return 0;
        var answer = Take(8);
        (_fontLength, _fontStart) = (BinaryPrimitives.ReadInt32LittleEndian(answer), BinaryPrimitives.ReadInt32LittleEndian(answer[4..]));
        return ++_font;
    }

    private void ReadFont(int at, Span<byte> target)
    {
        if (_unwanted) throw new IOException();
        while (target.Length > 0)
        {
            var part = target[..Math.Min(target.Length, PageTalk.MostBytes)];
            var ask = _numbers.AsSpan(0, 9);
            ask[0] = (byte)Say.FontBytesPlease;
            BinaryPrimitives.WriteInt32LittleEndian(ask[1..], at);
            BinaryPrimitives.WriteInt32LittleEndian(ask[5..], part.Length);
            output.Write(ask);
            output.Flush();
            if (input.ReadByte() != 1) throw new IOException();
            input.ReadExactly(part);
            at += part.Length;
            target = target[part.Length..];
        }
    }

    private bool StillWanted()
    {
        if (_unwanted) return false;
        if (Stopwatch.GetElapsedTime(_asked) < BetweenQuestions) return true;
        output.WriteByte((byte)Say.StillWanted);
        output.Flush();
        var wanted = input.ReadByte() == 1;
        _asked = Stopwatch.GetTimestamp();
        _unwanted = !wanted;
        return wanted;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* MapFont(void* _, int weight, int italic, int charset, int pitch, byte* name, int* exact)
    {
        try { return (void*)_current!.FindFont(weight, italic != 0, charset, pitch, MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name)); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// The size of what is asked for, and as much of it as there is room for. As in Windows, a collection is asked for by its
    /// own name, and no name means the font and all that follows it in the file: PDFium finds the place of the font from both sizes.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static CULong GetFontData(void* _, void* font, uint table, byte* target, CULong room)
    {
        try
        {
            var me = _current!;
            if ((nint)font != me._font || table is not (0 or Collection) || table == Collection && me._fontStart == 0) return default;
            var from = table == 0 ? me._fontStart : 0;
            var size = me._fontLength - from;
            if (target != null) me.ReadFont(from, new(target, (int)Math.Min(room.Value, (nuint)size)));
            return new((nuint)size);
        }
        catch (Exception)
        {
            _current!.Missed();
            return default;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DeleteFont(void* _, void* font) { }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NeedToPauseNow(PauseStruct* _)
    {
        try { return _current!.StillWanted() ? 0 : 1; }
        catch (Exception) { return 1; }
    }
}
