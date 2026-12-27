using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Xunit;

namespace Fast.Ocr.Tests;

/// <summary>Reading needs FAST_OCR_PARTS: the folder with the networks and, on Windows, the library that runs them.</summary>
public sealed class OcrTests(ITestOutputHelper log)
{
    private static readonly ReadLine Some = new(-1.5, 2, 300, 20, 0.25, [new("臺", 0, 20), new("𠮷", 20, 40.5), new(" ", 40.5, 41)], 0.75);

    internal static Picture Page()
    {
        using var file = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "page.gray.gz")), CompressionMode.Decompress);
        var content = new MemoryStream();
        file.CopyTo(content);
        var (bytes, width, height) = (content.ToArray(), 0, 0);
        (width, height) = (BinaryPrimitives.ReadInt32LittleEndian(bytes), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        return new([.. bytes.Skip(8).SelectMany(b => new[] { b, b, b, (byte)0 })], width, height);
    }

    internal static Picture Turn(Picture p)
    {
        var turned = new byte[p.Pixels.Length];
        for (var y = 0; y < p.Height; y++)
            for (var x = 0; x < p.Width; x++) p.Pixels.AsSpan((y * p.Width + x) * 4, 4).CopyTo(turned.AsSpan((x * p.Height + p.Height - 1 - y) * 4));
        return new(turned, p.Height, p.Width);
    }

    internal static string Parts()
    {
        var folder = Environment.GetEnvironmentVariable("FAST_OCR_PARTS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "FAST_OCR_PARTS is not set.");
        return Path.GetFullPath(folder);
    }

    internal static void AssertPage(IReadOnlyList<ReadLine> lines)
    {
        // The letter O and the digit 0 look the same in this font.
        var text = string.Join('\n', lines.Select(l => l.Text)).Replace('O', '0');
        Assert.StartsWith("設備清冊", text);
        foreach (var part in (string[])["筆記型電腦", "P037", "P085", "三日內確認", "Please check the list"]) Assert.Contains(part, text);
        Assert.True(text.IndexOf("P037", StringComparison.Ordinal) < text.IndexOf("P085", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_page_is_read_in_every_direction(int turns)
    {
        using var reader = new PageReader(Parts());
        var picture = Page();
        for (var i = 0; i < turns; i++) picture = Turn(picture);
        var clock = Stopwatch.StartNew();
        var lines = reader.Read(picture);
        log.WriteLine($"{clock.ElapsedMilliseconds} ms");
        AssertPage(lines);
        Assert.Equal(lines.Count, OcrFormat.Read(OcrFormat.Write(lines).AsSpan(4), picture.Width, picture.Height).Count);
    }

    [Fact]
    public void A_conversation()
    {
        using var reader = new PageReader(Parts());
        var white = Enumerable.Repeat((byte)255, 4 * 60 * 80).ToArray();
        byte[] input = [.. OcrFormat.Head(1, 1), 0, 0, 0, 0, .. OcrFormat.Head(60, 80), .. white];
        var output = new MemoryStream();
        Assert.True(Conversation.Go(reader, new MemoryStream(input), output));
        Assert.Equal([.. OcrFormat.Write([]), .. OcrFormat.Write([]), .. OcrFormat.Write([])], output.ToArray());
        foreach (var bad in (byte[][])[input[..^1], [.. input, 1], new byte[8], [255, 255, 255, 255, 1, 0, 0, 0], [0x10, 0x27, 0, 0, 0x10, 0x27, 0, 0]])
            Assert.False(Conversation.Go(reader, new MemoryStream(bad), new MemoryStream()));
    }

    [Fact]
    public void Answers()
    {
        var answer = OcrFormat.Write([Some, Some with { Characters = [] }])[4..];
        // The parser in Rust is tested with the same bytes.
        if (Environment.GetEnvironmentVariable("FAST_WRITE_CASES") is { Length: > 0 } place) File.WriteAllLines(place, answer.Chunk(32).Select(Convert.ToHexString));
        else Assert.Equal(Convert.FromHexString(string.Concat(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "answer.hex")))), answer);
        var lines = OcrFormat.Read(answer, 400, 100);
        Assert.Equal(2, lines.Count);
        Assert.Equal(Some with { Characters = lines[0].Characters }, lines[0]);
        Assert.Equal(Some.Characters, lines[0].Characters);
        for (var length = 0; length < answer.Length; length++) Assert.Throws<WrongOcrAnswerException>(() => OcrFormat.Read(answer[..length], 400, 100));
        Assert.Throws<WrongOcrAnswerException>(() => OcrFormat.Read([.. answer, 0], 400, 100));
        Assert.Throws<WrongOcrAnswerException>(() => OcrFormat.Read([2, .. answer[1..]], 400, 100));
        Assert.Throws<WrongOcrAnswerException>(() => OcrFormat.Read([1, 255, 255, 255, 255], 400, 100));
        foreach (var wrong in (ReadLine[])[Some with { X = double.NaN }, Some with { Width = double.PositiveInfinity }, Some with { Y = 1e6 }, Some with { Height = -1 }, Some with { Sure = 1.1 },
            Some with { Characters = [new("", 0, 1)] }, Some with { Characters = [new("a", 5, 4)] }])
            Assert.Throws<WrongOcrAnswerException>(() => OcrFormat.Read(OcrFormat.Write([wrong]).AsSpan(4), 400, 100));
    }

    // Finding lines

    [Fact]
    public void The_smallest_box_follows_a_tilted_line()
    {
        var (sin, cos) = Math.SinCos(0.1);
        var points = new List<(int X, int Y)>();
        for (var along = 0; along <= 400; along += 2)
            for (var across = 0; across <= 30; across += 2) points.Add(((int)Math.Round(100 + along * cos - across * sin), (int)Math.Round(200 + along * sin + across * cos)));
        var box = LineFinder.SmallestBox(points);
        Assert.Equal(0.1, box.Angle, 2);
        Assert.InRange(box.Width, 397, 403);
        Assert.InRange(box.Height, 28, 33);
    }

    [Fact]
    public void Columns_are_read_one_after_the_other_and_tables_row_by_row()
    {
        static string Order(params (string Text, double X, double Y, double Width)[] lines) => string.Concat(ReadingOrder.Sort(
            [.. lines.Reverse().Select(l => new ReadLine(l.X, l.Y, l.Width, 10, 0, [new ReadCharacter(l.Text, 0, l.Width)], 1))], 0).Select(l => l.Text));
        var columns = Enumerable.Range(0, 5).SelectMany(i => new[] { ($"L{i}", 50.0, 100 + i * 15.0, 200.0), ($"R{i}", 270.0, 100 + i * 15.0, 200.0) });
        Assert.Equal("TL0L1L2L3L4R0R1R2R3R4", Order([("T", 50, 50, 420), .. columns]));
        var table = Enumerable.Range(0, 5).SelectMany(i => new[] { ($"L{i}", 50.0, 100 + i * 15.0, 60.0), ($"R{i}", 270.0, 102 + i * 15.0, 40.0), ($"E{i}", 430.0, 98 + i * 15.0, 40.0) });
        Assert.Equal("L0R0E0L1R1E1L2R2E2L3R3E3L4R4E4", Order([.. table]));
    }

    [Fact]
    public void Short_lines_follow_the_direction_of_long_ones()
    {
        static ReadBox Of(double width, double angle) => new(new Box(300, 300, width, 20, angle), []);
        var result = PageReader.Straighten([Of(900, 0.012), Of(800, 0.011), Of(60, 0), Of(60, 0.3)]);
        Assert.Equal(0.012, result[2].Box.Angle);
        Assert.Equal(0.3, result[3].Box.Angle);
        Assert.Empty(PageReader.Straighten([]));
    }
}
