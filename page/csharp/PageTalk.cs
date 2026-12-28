using System.Buffers.Binary;
using System.Text;

namespace Fast.Page;

/// <summary>What a request or a message is. DESIGN.md says what follows each.</summary>
public enum Ask : byte { Open = 1, Draw = 2 }

public enum Say : byte { Answer = 0, Failure = 1, BytesPlease = 2, FontPlease = 3, FontBytesPlease = 4, StillWanted = 5 }

/// <summary>Why a document does not open or a page is not drawn.</summary>
public enum PageFailure : byte { Damaged = 1, Password = 2, Locked = 3, Page = 4, Stopped = 5, TooLarge = 6 }

/// <summary>The program did not keep to the format. It has to be ended.</summary>
public sealed class WrongPageAnswerException() : IOException("The answer of the reader does not follow its format.");

/// <summary>The part of a page to draw. The whole page has PageWidth × PageHeight, and X, Y is the corner of the part.</summary>
public readonly record struct PagePart(int Page, int X, int Y, int Width, int Height, int PageWidth, int PageHeight, byte Turns);

public sealed record OpenedPages(int Count, float Width, float Height);

/// <summary>
/// A font that a document names but does not contain. Name is what the document says, in no certain encoding; Charset and Pitch
/// are those of LOGFONT in Windows.
/// </summary>
public readonly ref struct WantedFont
{
    public required int Weight { get; init; }
    public required bool Italic { get; init; }
    public required int Charset { get; init; }
    public required int Pitch { get; init; }
    public required ReadOnlySpan<byte> Name { get; init; }
}

/// <summary>Where the fonts come from that a document does not contain. The reader may ask for any name, and gets only fonts.</summary>
public interface IPageFonts
{
    /// <summary>
    /// The size of the file with this font, or with one that can take its place, and where the font starts in it: 0 unless the
    /// file is a collection. Null when there is none.
    /// </summary>
    (int Length, int Start)? Find(WantedFont wanted);

    /// <summary>Fills the whole span from this place of the file that was found last, or returns false.</summary>
    bool Read(int at, Span<byte> target);
}

/// <summary>
/// The side of the program that shows a document, over the two pipes. It alone has the file: the reader asks for the bytes
/// that it needs, and whatever it asks for, it gets nothing but that file and fonts. It may ask for
/// ever, so every question needs a limit in time that ends the reader, as Isolated.Talk has it. After Open or Draw has
/// thrown once it has begun to talk, both throw InvalidOperationException: the reader has to be ended.
/// </summary>
/// <param name="read">Fills the whole span from this place of the document, or returns false.</param>
/// <param name="fonts">Without it, PDFium uses the few fonts that it brings along.</param>
public sealed class PageTalk(Stream input, Stream output, long length, PageTalk.Reading read, IPageFonts? fonts = null)
{
    public delegate bool Reading(long at, Span<byte> target);

    public const int MostBytes = 1 << 20, MostPages = 1_000_000, MostSide = 32_768;
    public const long MostPixels = 100_000_000;
    public const float MostPoints = 1e7f;
    private readonly byte[] _numbers = new byte[256];
    private int _fontLength;
    // Set while a question is open. It stays when that ends with an exception, and the two sides are out of step then.
    private bool _open;
    private byte[] _block = new byte[64 * 1024];

    /// <summary>Null in Pages when there is a failure.</summary>
    public (OpenedPages? Pages, PageFailure Failure) Open(string? password)
    {
        var secret = Encoding.UTF8.GetBytes(password ?? "");
        var head = _numbers.AsSpan(0, 11);
        head[0] = (byte)Ask.Open;
        BinaryPrimitives.WriteInt64LittleEndian(head[1..], length);
        BinaryPrimitives.WriteUInt16LittleEndian(head[9..], checked((ushort)secret.Length));
        Begin();
        input.Write(head);
        input.Write(secret);
        if (Answer(out _) is { } failure)
        {
            if (failure is PageFailure.Page or PageFailure.Stopped) throw new WrongPageAnswerException();
            _open = false;
            return (null, failure);
        }
        var answer = Take(12);
        var (count, width, height) = (BinaryPrimitives.ReadInt32LittleEndian(answer), BinaryPrimitives.ReadSingleLittleEndian(answer[4..]), BinaryPrimitives.ReadSingleLittleEndian(answer[8..]));
        if (count is < 1 or > MostPages || !(width is > 0 and <= MostPoints) || !(height is > 0 and <= MostPoints)) throw new WrongPageAnswerException();
        _open = false;
        return (new(count, width, height), default);
    }

    /// <summary>Blue, green, red and one byte to ignore for each point, row by row. When it stops, the pixels are left as they are.</summary>
    public PageFailure? Draw(PagePart part, Span<byte> pixels, CancellationToken stop = default)
    {
        if (part.Width is < 1 or > MostSide || part.Height is < 1 or > MostSide || (long)part.Width * part.Height > MostPixels) throw new ArgumentOutOfRangeException(nameof(part));
        if (pixels.Length != part.Width * part.Height * 4) throw new ArgumentException("The size does not fit.", nameof(pixels));
        var head = _numbers.AsSpan(0, 30);
        head[0] = (byte)Ask.Draw;
        ReadOnlySpan<int> numbers = [part.Page, part.X, part.Y, part.Width, part.Height, part.PageWidth, part.PageHeight];
        for (var i = 0; i < numbers.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(head[(1 + i * 4)..], numbers[i]);
        head[29] = part.Turns;
        Begin();
        input.Write(head);
        var failure = Answer(out var stopped, stop);
        // A reader may have finished the picture just as it was told to stop. It is read, so that the two sides stay in
        // step, and dropped: the caller has no use for it and gets the same as for one that stopped.
        if (failure is null && stopped)
        {
            for (var left = pixels.Length; left > 0; left -= Math.Min(left, _block.Length)) output.ReadExactly(_block, 0, Math.Min(left, _block.Length));
            failure = PageFailure.Stopped;
        }
        else if (failure is null) output.ReadExactly(pixels);
        else if (failure is not (PageFailure.Page or PageFailure.Stopped)) throw new WrongPageAnswerException();
        _open = false;
        return failure;
    }

    private void Begin()
    {
        if (_open) throw new InvalidOperationException("An earlier question did not come to its end.");
        _open = true;
    }

    /// <summary>Gives the reader what it asks for until it answers. Null when it does, and its answer follows.</summary>
    /// <param name="stopped">Whether the reader was told that the page is no longer wanted.</param>
    private PageFailure? Answer(out bool stopped, CancellationToken stop = default)
    {
        stopped = false;
        while (true)
        {
            var kind = (Say)Take(1)[0];
            if (stopped && kind is not (Say.Answer or Say.Failure)) throw new WrongPageAnswerException();
            switch (kind)
            {
                case Say.Answer:
                    return null;
                case Say.Failure:
                    var failure = (PageFailure)Take(1)[0];
                    // A reader stops only when it was told to.
                    return Enum.IsDefined(failure) && (failure != PageFailure.Stopped || stopped) ? failure : throw new WrongPageAnswerException();
                case Say.BytesPlease:
                    var place = Take(12);
                    Give(BinaryPrimitives.ReadInt64LittleEndian(place), BinaryPrimitives.ReadInt32LittleEndian(place[8..]));
                    break;
                case Say.FontPlease:
                    Find();
                    break;
                case Say.FontBytesPlease:
                    var part = Take(8);
                    GiveFont(BinaryPrimitives.ReadInt32LittleEndian(part), BinaryPrimitives.ReadInt32LittleEndian(part[4..]));
                    break;
                case Say.StillWanted:
                    stopped = stop.IsCancellationRequested;
                    input.WriteByte(stopped ? (byte)0 : (byte)1);
                    break;
                default:
                    throw new WrongPageAnswerException();
            }
        }
    }

    private void Give(long at, int count)
    {
        if (count is < 1 or > MostBytes || at < 0 || at > length - count) throw new WrongPageAnswerException();
        Send(read(at, Room(count)), count);
    }

    private void Find()
    {
        var head = Take(14);
        var (weight, italic, charset, pitch) = (BinaryPrimitives.ReadInt32LittleEndian(head), head[4] != 0, BinaryPrimitives.ReadInt32LittleEndian(head[5..]), BinaryPrimitives.ReadInt32LittleEndian(head[9..]));
        var name = Take(head[13]);
        var found = fonts?.Find(new() { Weight = weight, Italic = italic, Charset = charset, Pitch = pitch, Name = name });
        _fontLength = found?.Length ?? 0;
        if (found is { } font)
        {
            var room = Room(8);
            BinaryPrimitives.WriteInt32LittleEndian(room, font.Length);
            BinaryPrimitives.WriteInt32LittleEndian(room[4..], font.Start);
        }
        Send(found is not null, 8);
    }

    private void GiveFont(int at, int count)
    {
        if (count is < 1 or > MostBytes || at < 0 || at > _fontLength - count) throw new WrongPageAnswerException();
        Send(fonts!.Read(at, Room(count)), count);
    }

    /// <summary>Room for an answer of this many bytes, after the one that says whether there is an answer.</summary>
    private Span<byte> Room(int count)
    {
        if (_block.Length < count + 1) _block = new byte[count + 1];
        return _block.AsSpan(1, count);
    }

    private void Send(bool there, int count)
    {
        _block[0] = there ? (byte)1 : (byte)0;
        input.Write(_block.AsSpan(0, there ? count + 1 : 1));
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        output.ReadExactly(_numbers, 0, count);
        return _numbers.AsSpan(0, count);
    }
}
