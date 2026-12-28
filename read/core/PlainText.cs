using System.Buffers;
using System.Text;

namespace Fast.Read;

/// <summary>A text file: which encoding, and its lines. Bytes that are no text are shown as such, never as a question mark.</summary>
internal static class PlainText
{
    static PlainText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static void Read(ReadOnlySpan<byte> file, TextEncoding asked, Answer answer)
    {
        var (encoding, marks, skip) = Choose(file, asked);
        answer.Document(DocumentKind.Text, encoding, marks);
        answer.Section(SectionKind.Body, "");
        var decoding = new Decoding(encoding);
        var rest = file[skip..];
        while (!rest.IsEmpty)
        {
            var (length, ending) = Line(rest, encoding);
            var width = encoding is TextEncoding.Utf16 or TextEncoding.Utf16BigEndian ? 2 : 1;
            var end = ending == 0 ? LineEnd.None : ending == 2 * width ? LineEnd.CrLf : IsFeed(rest[length..], encoding) ? LineEnd.Lf : LineEnd.Cr;
            answer.Paragraph(Decode(rest[..length], decoding), end: end);
            rest = rest[(length + ending)..];
        }
    }

    private static (TextEncoding Encoding, DocumentMarks Marks, int Skip) Choose(ReadOnlySpan<byte> file, TextEncoding asked)
    {
        (TextEncoding Encoding, int Length) mark = file.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? (TextEncoding.Utf8, 3)
            : file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) ? (TextEncoding.Utf16, 2)
            : file.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) ? (TextEncoding.Utf16BigEndian, 2) : default;
        if (asked != TextEncoding.None) return (asked, asked == mark.Encoding ? DocumentMarks.ByteOrderMark : DocumentMarks.None, asked == mark.Encoding ? mark.Length : 0);
        if (mark.Length > 0) return (mark.Encoding, DocumentMarks.ByteOrderMark, mark.Length);

        // UTF-16 shows at the start. Whether it is UTF-8 is only known at the end, and the two other encodings can be told
        // apart only where there is more than plain letters, which may be anywhere.
        var sample = file[..Math.Min(file.Length, 1 << 20)];
        if (!sample.Contains((byte)0))
        {
            if (System.Text.Unicode.Utf8.IsValid(file)) return (TextEncoding.Utf8, file.ContainsAnyInRange((byte)0x80, (byte)0xFF) ? DocumentMarks.None : DocumentMarks.Guessed, 0);
            if (IsNearlyUtf8(file)) return (TextEncoding.Utf8, DocumentMarks.Guessed, 0);
        }
        if (sample.Contains((byte)0))
        {
            // Plain letters in UTF-16 have their zero always on the same side.
            int even = 0, odd = 0;
            for (var i = 0; i < sample.Length; i++)
                if (sample[i] == 0) _ = i % 2 == 0 ? even++ : odd++;
            if (odd > 4 * even && odd > sample.Length / 20) return (TextEncoding.Utf16, DocumentMarks.Guessed, 0);
            if (even > 4 * odd && even > sample.Length / 20) return (TextEncoding.Utf16BigEndian, DocumentMarks.Guessed, 0);
            throw new RefusedException(Refusal.Unknown);
        }
        return (Score(file, TextEncoding.Big5) >= Score(file, TextEncoding.Gb18030) ? TextEncoding.Big5 : TextEncoding.Gb18030, DocumentMarks.Guessed, 0);
    }

    /// <summary>
    /// UTF-8 with a few broken places, such as a character cut at the end: at least three characters beyond plain letters,
    /// and no more broken places than one in a hundred of them, one in any case. Text in Big5 or GB18030 has far more.
    /// </summary>
    private static bool IsNearlyUtf8(ReadOnlySpan<byte> file)
    {
        var (valid, broken) = (0, 0);
        // A character has two bytes at least, so more broken places than this are too many, however the rest goes.
        var most = Math.Max(1, file.Length / 200);
        for (var at = file.IndexOfAnyInRange((byte)0x80, (byte)0xFF); at >= 0; at = file.IndexOfAnyInRange((byte)0x80, (byte)0xFF))
        {
            file = file[at..];
            if (Rune.DecodeFromUtf8(file, out _, out var used) == OperationStatus.Done) valid++;
            else if (++broken > most) return false;
            file = file[used..];
        }
        return valid >= 3 && broken <= Math.Max(1, valid / 100);
    }

    /// <summary>How well bytes fit: frequent characters count, bytes that are no text count heavily against.</summary>
    private static double Score(ReadOnlySpan<byte> file, TextEncoding encoding)
    {
        var (good, bad, all) = (0, 0, 0);
        for (var i = 0; i < file.Length; i++)
        {
            var lead = file[i];
            if (lead < 0x80) continue;
            all++;
            if (i + 1 == file.Length) break;
            var trail = file[++i];
            if (encoding == TextEncoding.Big5)
            {
                // The first level holds the common characters; A1 to A3 are signs.
                if (lead is < 0xA1 or > 0xF9 || trail is not (>= 0x40 and <= 0x7E or >= 0xA1 and <= 0xFE)) bad++;
                else if (lead is >= 0xA4 and <= 0xC6 || (lead == 0xA1 && trail < 0x80)) good++;
            }
            else
            {
                if (lead is 0x80 or 0xFF || trail is < 0x30 or 0x7F or 0xFF) bad++;
                else if (trail < 0x40) i += 2;
                else if (lead is >= 0xB0 and <= 0xD7 && trail >= 0xA1 || (lead is 0xA1 or 0xA3 && trail >= 0xA1)) good++;
            }
        }
        return all == 0 ? 0 : (good - 10.0 * bad) / all;
    }

    /// <summary>The length of the first line and of its end.</summary>
    private static (int Length, int Ending) Line(ReadOnlySpan<byte> text, TextEncoding encoding)
    {
        if (encoding is not (TextEncoding.Utf16 or TextEncoding.Utf16BigEndian))
        {
            // No second byte of TextEncoding.Big5 or GB18030 is a line end.
            var at = text.IndexOfAny((byte)'\n', (byte)'\r');
            if (at < 0) return (text.Length, 0);
            return (at, text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? 2 : 1);
        }
        for (var i = 0; i + 1 < text.Length; i += 2)
        {
            if (IsFeed(text[i..], encoding)) return (i, 2);
            if (Unit(text[i..], encoding) == '\r') return (i, i + 3 < text.Length && IsFeed(text[(i + 2)..], encoding) ? 4 : 2);
        }
        return (text.Length, 0);
    }

    private static bool IsFeed(ReadOnlySpan<byte> text, TextEncoding encoding) => encoding is TextEncoding.Utf16 or TextEncoding.Utf16BigEndian ? Unit(text, encoding) == '\n' : text[0] == '\n';

    private static int Unit(ReadOnlySpan<byte> text, TextEncoding encoding) => encoding == TextEncoding.Utf16 ? text[0] | text[1] << 8 : text[0] << 8 | text[1];

    /// <summary>So many bytes of text are more characters than a text may have, as each takes at most four.</summary>
    private const int TooLong = 4 * Limits.TextLength + 4;

    /// <summary>
    /// The text of one line. Bytes that do not fit are given as digits. Nothing more of a line is read after a piece that
    /// is too long for a text: the answer is incomplete then, and a line without an end could take all the memory.
    /// </summary>
    private static List<Run> Decode(ReadOnlySpan<byte> line, Decoding decoding)
    {
        if (line.IsEmpty) return [];
        if (line.Length <= TooLong && decoding.Text(line) is { } all) return [new(RunMarks.None, all)];
        // Character by character: how many bytes of a wrong one are left out is different in every decoder.
        var runs = new Runs();
        var (start, bad) = (0, false);
        for (var at = 0; at < line.Length;)
        {
            var length = decoding.Character(line[at..]);
            if (at > start && length == 0 != bad)
            {
                Add(line[start..at]);
                start = at;
            }
            bad = length == 0;
            // Two digits a byte, so fewer bytes that are no text are too long already.
            if (at - start >= (bad ? Limits.TextLength : TooLong))
            {
                Add(line[start..at]);
                return runs.Take();
            }
            // UTF-16 goes on at the next pair of bytes, everything else at the next byte.
            at += bad ? Math.Min(decoding.Unit, line.Length - at) : length;
        }
        Add(line[start..]);
        return runs.Take();

        // Two digits a byte: this much is still longer than a text may be, so the cut is told of, and no more is made.
        void Add(ReadOnlySpan<byte> piece) =>
            runs.Add(bad ? Convert.ToHexString(piece[..Math.Min(piece.Length, Limits.TextLength)]) : decoding.Text(piece)!, bad ? RunMarks.Unreadable : RunMarks.None);
    }

    /// <summary>An encoding that says when bytes are no text. No exceptions: a file can have a hundred million such places.</summary>
    private sealed class Decoding
    {
        private readonly Encoding _encoding;
        private readonly Watch _watch = new();

        public Decoding(TextEncoding encoding)
        {
            var page = encoding switch
            {
                TextEncoding.Utf8 => 65001,
                TextEncoding.Utf16 => 1200,
                TextEncoding.Utf16BigEndian => 1201,
                TextEncoding.Big5 => 950,
                TextEncoding.Gb18030 => 54936,
                _ => throw new RefusedException(Refusal.Unknown),
            };
            _encoding = Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, _watch);
            Unit = page is 1200 or 1201 ? 2 : 1;
        }

        /// <summary>The bytes that belong together in any case.</summary>
        public int Unit { get; }

        /// <summary>Null when not all of it is text.</summary>
        public string? Text(ReadOnlySpan<byte> bytes)
        {
            _watch.Wrong = false;
            var text = _encoding.GetString(bytes);
            return _watch.Wrong ? null : text;
        }

        /// <summary>The length of the first character, or 0.</summary>
        public int Character(ReadOnlySpan<byte> bytes)
        {
            if (_encoding is UTF8Encoding) return Rune.DecodeFromUtf8(bytes, out _, out var used) == OperationStatus.Done ? used : 0;
            Span<char> place = stackalloc char[4];
            for (var length = Unit; length <= 4 && length <= bytes.Length; length += Unit)
            {
                _watch.Wrong = false;
                if (_encoding.GetChars(bytes[..length], place) > 0 && !_watch.Wrong) return length;
            }
            return 0;
        }

        private sealed class Watch : DecoderFallback
        {
            public bool Wrong;

            public override int MaxCharCount => 0;
            public override DecoderFallbackBuffer CreateFallbackBuffer() => new Nothing(this);

            private sealed class Nothing(Watch watch) : DecoderFallbackBuffer
            {
                public override int Remaining => 0;
                public override char GetNextChar() => '\0';
                public override bool MovePrevious() => false;
                public override bool Fallback(byte[] bytesUnknown, int index)
                {
                    watch.Wrong = true;
                    return false;
                }
            }
        }
    }
}
