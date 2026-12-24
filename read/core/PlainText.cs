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
        var decoder = Make(encoding);
        var rest = file[skip..];
        while (!rest.IsEmpty)
        {
            var (length, ending) = Line(rest, encoding);
            var width = encoding is TextEncoding.Utf16 or TextEncoding.Utf16BigEndian ? 2 : 1;
            var end = ending == 0 ? LineEnd.None : ending == 2 * width ? LineEnd.CrLf : IsFeed(rest[length..], encoding) ? LineEnd.Lf : LineEnd.Cr;
            answer.Paragraph(Decode(rest[..length], decoder), end: end);
            rest = rest[(length + ending)..];
        }
    }

    private static Encoding Make(TextEncoding encoding) => encoding switch
    {
        TextEncoding.Utf8 => new UTF8Encoding(false, true),
        TextEncoding.Utf16 => new UnicodeEncoding(false, false, true),
        TextEncoding.Utf16BigEndian => new UnicodeEncoding(true, false, true),
        TextEncoding.Big5 => Encoding.GetEncoding(950, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        TextEncoding.Gb18030 => Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        _ => throw new RefusedException(Refusal.Unknown),
    };

    private static (TextEncoding Encoding, DocumentMarks Marks, int Skip) Choose(ReadOnlySpan<byte> file, TextEncoding asked)
    {
        (TextEncoding Encoding, int Length) mark = file.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? (TextEncoding.Utf8, 3)
            : file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) ? (TextEncoding.Utf16, 2)
            : file.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) ? (TextEncoding.Utf16BigEndian, 2) : default;
        if (asked != TextEncoding.None) return (asked, asked == mark.Encoding ? DocumentMarks.ByteOrderMark : DocumentMarks.None, asked == mark.Encoding ? mark.Length : 0);
        if (mark.Length > 0) return (mark.Encoding, DocumentMarks.ByteOrderMark, mark.Length);

        var sample = file[..Math.Min(file.Length, 1 << 20)];
        if (System.Text.Unicode.Utf8.IsValid(WithoutCut(sample, file.Length)) && !sample.Contains((byte)0)) return (TextEncoding.Utf8, sample.ContainsAnyInRange((byte)0x80, (byte)0xFF) ? DocumentMarks.None : DocumentMarks.Guessed, 0);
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
        return (Score(sample, TextEncoding.Big5) >= Score(sample, TextEncoding.Gb18030) ? TextEncoding.Big5 : TextEncoding.Gb18030, DocumentMarks.Guessed, 0);
    }

    /// <summary>The sample may end inside a character.</summary>
    private static ReadOnlySpan<byte> WithoutCut(ReadOnlySpan<byte> sample, int whole)
    {
        if (sample.Length == whole) return sample;
        var end = sample.Length;
        while (end > sample.Length - 4 && (sample[end - 1] & 0xC0) == 0x80) end--;
        return sample[..(end - 1)];
    }

    /// <summary>How well bytes fit: frequent characters count, bytes that are no text count heavily against.</summary>
    private static double Score(ReadOnlySpan<byte> sample, TextEncoding encoding)
    {
        var (good, bad, all) = (0, 0, 0);
        for (var i = 0; i < sample.Length; i++)
        {
            var lead = sample[i];
            if (lead < 0x80) continue;
            all++;
            if (i + 1 == sample.Length) break;
            var trail = sample[++i];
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

    private static List<Run> Decode(ReadOnlySpan<byte> line, Encoding encoding)
    {
        try { return line.IsEmpty ? [] : [new(RunMarks.None, encoding.GetString(line))]; }
        catch (DecoderFallbackException) { }
        // Only now, because it is slow: piece by piece, with what does not fit as digits.
        var runs = new Runs();
        while (!line.IsEmpty)
        {
            var length = Whole(line, encoding);
            if (length > 0) runs.Add(encoding.GetString(line[..length]));
            line = line[length..];
            if (line.IsEmpty) break;
            // UTF-16 goes on at the next pair of bytes, everything else at the next byte.
            var step = encoding is UnicodeEncoding ? 2 : 1;
            var bad = step;
            while (bad < line.Length && Whole(line[bad..Math.Min(bad + 4, line.Length)], encoding) == 0) bad += step;
            bad = Math.Min(bad, line.Length);
            runs.Add(Convert.ToHexString(line[..bad]), RunMarks.Unreadable);
            line = line[bad..];
        }
        return runs.Take();
    }

    /// <summary>How many bytes from the start are text.</summary>
    private static int Whole(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        Span<char> place = stackalloc char[4];
        var length = 0;
        var decoder = encoding.GetDecoder();
        for (var i = 0; i < bytes.Length; i++)
        {
            try
            {
                if (decoder.GetChars(bytes.Slice(i, 1), place, flush: false) > 0) length = i + 1;
            }
            catch (DecoderFallbackException) { break; }
        }
        return length;
    }
}
