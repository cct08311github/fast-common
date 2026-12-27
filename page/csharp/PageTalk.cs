using System.Buffers.Binary;
using System.Text;

namespace Fast.Page;

/// <summary>What a request or a message is. DESIGN.md says what follows each.</summary>
public enum Ask : byte { Open = 1, Draw = 2 }

public enum Say : byte { Answer = 0, Failure = 1, BytesPlease = 2 }

/// <summary>Why a document does not open.</summary>
public enum PageFailure : byte { Damaged = 1, Password = 2, Locked = 3, Page = 4 }

/// <summary>The program did not keep to the format. It has to be ended.</summary>
public sealed class WrongPageAnswerException() : IOException("The answer of the reader does not follow its format.");

/// <summary>The part of a page to draw. The whole page has PageWidth × PageHeight, and X, Y is the corner of the part.</summary>
public readonly record struct PagePart(int Page, int X, int Y, int Width, int Height, int PageWidth, int PageHeight, byte Turns);

public sealed record OpenedPages(int Count, float Width, float Height);

/// <summary>
/// The side of the program that shows a document, over the two pipes. It alone has the file: the reader asks for the bytes
/// that it needs, and whatever it asks for, it gets nothing but that file.
/// </summary>
/// <param name="read">Fills the whole span from this place of the document, or returns false.</param>
public sealed class PageTalk(Stream input, Stream output, long length, PageTalk.Reading read)
{
    public delegate bool Reading(long at, Span<byte> target);

    public const int MostBytes = 1 << 20, MostPages = 1_000_000, MostSide = 32_768;
    public const long MostPixels = 100_000_000;
    private const float MostPoints = 1e7f;
    private readonly byte[] _numbers = new byte[64];
    private byte[] _block = new byte[64 * 1024];

    /// <summary>Null in Pages when there is a failure.</summary>
    public (OpenedPages? Pages, PageFailure Failure) Open(string? password)
    {
        var secret = Encoding.UTF8.GetBytes(password ?? "");
        var head = _numbers.AsSpan(0, 11);
        head[0] = (byte)Ask.Open;
        BinaryPrimitives.WriteInt64LittleEndian(head[1..], length);
        BinaryPrimitives.WriteUInt16LittleEndian(head[9..], checked((ushort)secret.Length));
        input.Write(head);
        input.Write(secret);
        if (Answer() is { } failure) return (null, failure);
        var answer = Take(12);
        var (count, width, height) = (BinaryPrimitives.ReadInt32LittleEndian(answer), BinaryPrimitives.ReadSingleLittleEndian(answer[4..]), BinaryPrimitives.ReadSingleLittleEndian(answer[8..]));
        if (count is < 1 or > MostPages || !(width is > 0 and <= MostPoints) || !(height is > 0 and <= MostPoints)) throw new WrongPageAnswerException();
        return (new(count, width, height), default);
    }

    /// <summary>Blue, green, red and one byte to ignore for each point, row by row.</summary>
    public PageFailure? Draw(PagePart part, Span<byte> pixels)
    {
        if (part.Width is < 1 or > MostSide || part.Height is < 1 or > MostSide || (long)part.Width * part.Height > MostPixels) throw new ArgumentOutOfRangeException(nameof(part));
        if (pixels.Length != part.Width * part.Height * 4) throw new ArgumentException("The size does not fit.", nameof(pixels));
        var head = _numbers.AsSpan(0, 30);
        head[0] = (byte)Ask.Draw;
        ReadOnlySpan<int> numbers = [part.Page, part.X, part.Y, part.Width, part.Height, part.PageWidth, part.PageHeight];
        for (var i = 0; i < numbers.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(head[(1 + i * 4)..], numbers[i]);
        head[29] = part.Turns;
        input.Write(head);
        if (Answer() is { } failure) return failure;
        output.ReadExactly(pixels);
        return null;
    }

    /// <summary>Gives the reader what it asks for until it answers. Null when it does, and its answer follows.</summary>
    private PageFailure? Answer()
    {
        while (true)
        {
            switch ((Say)Take(1)[0])
            {
                case Say.Answer:
                    return null;
                case Say.Failure:
                    return (PageFailure)Take(1)[0] is var failure && Enum.IsDefined(failure) ? failure : throw new WrongPageAnswerException();
                case Say.BytesPlease:
                    var place = Take(12);
                    Give(BinaryPrimitives.ReadInt64LittleEndian(place), BinaryPrimitives.ReadInt32LittleEndian(place[8..]));
                    break;
                default:
                    throw new WrongPageAnswerException();
            }
        }
    }

    private void Give(long at, int count)
    {
        if (count is < 1 or > MostBytes || at < 0 || at > length - count) throw new WrongPageAnswerException();
        if (_block.Length < count + 1) _block = new byte[count + 1];
        var there = read(at, _block.AsSpan(1, count));
        _block[0] = there ? (byte)1 : (byte)0;
        input.Write(_block.AsSpan(0, there ? count + 1 : 1));
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        output.ReadExactly(_numbers, 0, count);
        return _numbers.AsSpan(0, count);
    }
}
