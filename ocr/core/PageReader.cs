using System.Text;
using Microsoft.ML.OnnxRuntime;

namespace Fast.Ocr;

/// <summary>Reads the text in pictures with two small networks from PaddleOCR. Everything happens on this computer.</summary>
internal sealed class PageReader : IDisposable
{
    private const double SureEnough = 0.5, SureOfDirection = 0.8;
    private const int LinesToTry = 6;

    /// <summary>One processor stays free, so that the window of the caller keeps moving.</summary>
    private static readonly int Threads = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

    /// <summary>For our own loops over pixels, which keep to the same number as the networks.</summary>
    internal static readonly ParallelOptions Parallelism = new() { MaxDegreeOfParallelism = Threads };

    private readonly InferenceSession _finding, _reading;
    private readonly LineFinder _finder;
    private readonly LineReader _reader;

    private const string FindingFile = "PP-OCRv6_det_small.onnx", ReadingFile = "PP-OCRv6_rec_small.onnx";

    /// <param name="folder">Has the two networks and, on Windows, the library that runs them.</param>
    public PageReader(string folder)
    {
        NativeParts.Load(folder);
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Threads,
            EnableCpuMemArena = false,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        _finding = new(Path.Combine(folder, FindingFile), options);
        try { _reading = new(Path.Combine(folder, ReadingFile), options); }
        catch
        {
            _finding.Dispose();
            throw;
        }
        _finder = new LineFinder(_finding);
        _reader = new LineReader(_reading);
    }

    /// <summary>The lines in reading order. Places are in pixels of the picture.</summary>
    public IReadOnlyList<ReadLine> Read(Picture picture, CancellationToken ct = default)
    {
        var boxes = _finder.Find(picture);
        ct.ThrowIfCancellationRequested();
        if (boxes.Count == 0) return [];
        var turns = FindDirection(picture, boxes, ct);
        var read = _reader.Read(picture, boxes.Select(b => b.Turn(turns)).ToArray(), ct)
            .Where(r => r.Sure >= SureEnough && r.Chars.Any(c => !string.IsNullOrWhiteSpace(c.Text))).ToArray();
        var traditional = PrefersTraditional(read.SelectMany(r => r.Chars).ToArray(), _reader.IsTraditional);
        return ReadingOrder.Sort(Straighten(read).Select(r => ToLine(r, traditional)).ToArray(), turns);
    }

    /// <summary>How many quarter turns the page lies on its side, judged from how well a few lines can be read.</summary>
    private int FindDirection(Picture picture, IReadOnlyList<Box> boxes, CancellationToken ct)
    {
        var tall = boxes.Where(b => b.IsTall).Sum(b => b.Height) > boxes.Where(b => !b.IsTall).Sum(b => b.Width);
        var trial = boxes.OrderByDescending(b => Math.Max(b.Width, b.Height)).Take(LinesToTry).ToArray();
        var best = (Turns: tall ? 1 : 0, Sure: -1.0);
        foreach (var turns in tall ? new[] { 1, 3 } : [0, 2])
        {
            var sure = _reader.Read(picture, trial.Select(b => b.Turn(turns)).ToArray(), ct).Average(r => r.Sure);
            if (sure > best.Sure) best = (turns, sure);
            if (turns == 0 && sure >= SureOfDirection) break;
        }
        return best.Turns;
    }

    /// <summary>The network sometimes gives a simplified character on a page in traditional Chinese.</summary>
    internal static bool PrefersTraditional(ReadChar[] chars, Func<string, bool> isTraditional) =>
        !IsJapanese(chars) && chars.Count(c => isTraditional(c.Text)) > chars.Count(c => c.Traditional is not null);

    /// <summary>
    /// Japanese writes many characters like simplified or traditional Chinese, so none of them may be changed. Chinese text of
    /// Taiwan often has の, which therefore does not count, and one other kana can be a single name or a misread character.
    /// A long page can also name a shop or two in kana, so there must be at least one kana for 20 Han characters.
    /// </summary>
    private static bool IsJapanese(ReadChar[] chars)
    {
        var text = chars.SelectMany(c => c.Text).ToArray();
        var kana = text.Where(c => c != 'の' && c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ' or >= 'ｦ' and <= 'ｯ' or >= 'ｱ' and <= 'ﾝ').ToArray();
        var han = text.Count(c => c is >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF');
        return kana.Distinct().Skip(1).Any() && kana.Length * 20 >= han;
    }

    /// <summary>The direction of a short line is hard to see, so it follows the long lines of the page when it is close to theirs.</summary>
    internal static ReadBox[] Straighten(ReadBox[] read)
    {
        const double alike = 0.05, shortLine = 15;
        if (read.Length == 0) return read;
        var order = read.Select(r => r.Box).OrderBy(b => b.Angle).ToArray();
        var half = order.Sum(b => b.Width * b.Width) / 2;
        var middle = 0;
        for (var seen = order[0].Width * order[0].Width; seen < half && middle < order.Length - 1;) seen += order[++middle].Width * order[middle].Width;
        var angle = order[middle].Angle;
        return [.. read.Select(r => r.Box.Width < r.Box.Height * shortLine && Math.Abs(r.Box.Angle - angle) < alike ? r with { Box = r.Box with { Angle = angle } } : r)];
    }

    private static ReadLine ToLine(ReadBox read, bool traditional)
    {
        var box = read.Box;
        var chars = read.Chars;
        var text = new List<ReadCharacter>(chars.Count);
        // The box is larger than the ink, and a character reaches at most half its height from its middle.
        var reach = box.Height * 0.4;
        for (var i = 0; i < chars.Count; i++)
        {
            var middle = chars[i].Center * box.Width;
            var start = Math.Max(i == 0 ? 0 : (chars[i - 1].Center * box.Width + middle) / 2, middle - reach);
            var end = Math.Min(i == chars.Count - 1 ? box.Width : (chars[i + 1].Center * box.Width + middle) / 2, middle + reach);
            text.Add(new ReadCharacter(traditional && chars[i].Traditional is { } form ? form : chars[i].Text, start, Math.Max(end, start)));
        }
        var (x, y) = box.At(-box.Width / 2, -box.Height / 2);
        return new ReadLine(x, y, box.Width, box.Height, box.Angle, text, read.Sure);
    }

    public void Dispose()
    {
        _finding.Dispose();
        _reading.Dispose();
    }
}
