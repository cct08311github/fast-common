using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Fast.Ocr;

/// <summary>The answer does not follow SPEC.md, and nothing of it may be used.</summary>
public sealed class WrongOcrAnswerException() : Exception("The answer of the reader does not follow its format.");

/// <summary>Pictures and answers as in SPEC.md.</summary>
public static class OcrFormat
{
    public const int PictureHead = 8, MostSide = 10_000, MostPixels = 25_000_000, LongestAnswer = 32 << 20;
    private const int MostLines = 3000, MostCharacters = 10_000, LineLength = 6 * 8 + 4, CharacterLength = 1 + 1 + 2 * 8;
    private const byte Version = 1;

    /// <summary>The bytes before the pixels.</summary>
    public static byte[] Head(int width, int height)
    {
        if (!Allows(width, height)) throw new ArgumentOutOfRangeException(nameof(width), $"{width} × {height}");
        var head = new byte[PictureHead];
        BinaryPrimitives.WriteInt32LittleEndian(head, width);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), height);
        return head;
    }

    public static bool Allows(long width, long height) => width is >= 1 and <= MostSide && height is >= 1 and <= MostSide && width * height <= MostPixels;

    /// <summary>The answer with its length in front.</summary>
    public static byte[] Write(IReadOnlyList<ReadLine> lines)
    {
        var output = new ArrayBufferWriter<byte>();
        Number(0);
        output.Write([Version]);
        Number(lines.Count);
        foreach (var line in lines)
        {
            foreach (var value in (ReadOnlySpan<double>)[line.X, line.Y, line.Width, line.Height, line.Angle, line.Sure]) Real(value);
            Number(line.Characters.Count);
            foreach (var (text, start, end) in line.Characters)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                // Its length has one byte; a longer one would move all that follows.
                if (bytes.Length > byte.MaxValue) throw new ArgumentException("A character is longer than the format has room for.", nameof(lines));
                output.Write([(byte)bytes.Length]);
                output.Write(bytes);
                Real(start);
                Real(end);
            }
        }
        var answer = output.WrittenSpan.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(answer, answer.Length - 4);
        return answer;

        void Number(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(output.GetSpan(4), value);
            output.Advance(4);
        }

        void Real(double value)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(output.GetSpan(8), value);
            output.Advance(8);
        }
    }

    /// <param name="answer">Without the length in front.</param>
    /// <exception cref="WrongOcrAnswerException"/>
    public static IReadOnlyList<ReadLine> Read(ReadOnlySpan<byte> answer, int width, int height)
    {
        var content = new Content(answer);
        if (content.Byte() != Version) throw new WrongOcrAnswerException();
        // A tilted line can begin outside of the picture and be longer than its sides.
        var far = 2.0 * (width + height);
        var lines = new ReadLine[content.Count(MostLines, LineLength)];
        for (var i = 0; i < lines.Length; i++)
        {
            var (x, y, along, across) = (content.Real(-far, far), content.Real(-far, far), content.Real(0, far), content.Real(0, far));
            var (angle, sure) = (content.Real(-7, 7), content.Real(0, 1));
            var characters = new ReadCharacter[content.Count(MostCharacters, CharacterLength)];
            for (var j = 0; j < characters.Length; j++)
            {
                var text = content.Text();
                var start = content.Real(0, far);
                characters[j] = new(text, start, content.Real(start, far));
            }
            lines[i] = new(x, y, along, across, angle, characters, sure);
        }
        return content.IsEmpty ? lines : throw new WrongOcrAnswerException();
    }

    private ref struct Content(ReadOnlySpan<byte> rest)
    {
        private static readonly UTF8Encoding Strict = new(false, true);
        private ReadOnlySpan<byte> _rest = rest;

        public readonly bool IsEmpty => _rest.IsEmpty;

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count > _rest.Length) throw new WrongOcrAnswerException();
            var taken = _rest[..count];
            _rest = _rest[count..];
            return taken;
        }

        public byte Byte() => Take(1)[0];

        /// <summary>No more room is made than was sent.</summary>
        public int Count(int most, int bytesEach) =>
            BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) is var count && count <= most && count <= _rest.Length / bytesEach ? (int)count : throw new WrongOcrAnswerException();

        /// <summary>What is not a number is in no range.</summary>
        public double Real(double least, double most) =>
            BinaryPrimitives.ReadDoubleLittleEndian(Take(8)) is var value && value >= least && value <= most ? value : throw new WrongOcrAnswerException();

        public string Text()
        {
            var bytes = Take(Byte());
            try { return bytes.IsEmpty ? throw new WrongOcrAnswerException() : Strict.GetString(bytes); }
            catch (DecoderFallbackException) { throw new WrongOcrAnswerException(); }
        }
    }
}
