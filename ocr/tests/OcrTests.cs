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

    [Fact]
    public void A_picture_has_sides_of_1_to_10000_and_at_most_25_million_pixels()
    {
        Assert.Equal([44, 1, 0, 0, 2, 0, 0, 0], OcrFormat.Head(300, 2));
        foreach (var (width, height) in ((int, int)[])[(1, 1), (10_000, 2500), (2500, 10_000), (5000, 5000)]) Assert.True(OcrFormat.Allows(width, height));
        foreach (var (width, height) in ((int, int)[])[(0, 1), (1, 0), (-1, 1), (10_001, 1), (1, 10_001), (10_000, 2501), (int.MaxValue, int.MaxValue)])
            Assert.Throws<ArgumentOutOfRangeException>(() => OcrFormat.Head(width, height));
    }

    // The table of SPEC.md, section 1, for a picture of 400 × 100: far is 1,000.

    private static void Refused(byte[] answer) => Assert.Throws<WrongOcrAnswerException>(() => OcrFormat.Read(answer, 400, 100));

    private static byte[] Answer(ReadLine line) => OcrFormat.Write([line])[4..];

    [Fact]
    public void Every_value_has_its_range()
    {
        ReadLine Start(double v) => Some with { Characters = [new("a", v, 1000)] };
        ReadLine End(double v) => Some with { Characters = [new("a", 10, v)] };
        foreach (var (least, most, line) in (ReadOnlySpan<(double, double, Func<double, ReadLine>)>)[
            (-1000, 1000, v => Some with { X = v }),
            (-1000, 1000, v => Some with { Y = v }),
            (0, 1000, v => Some with { Width = v }),
            (0, 1000, v => Some with { Height = v }),
            (-7, 7, v => Some with { Angle = v }),
            (0, 1, v => Some with { Sure = v }),
            (0, 1000, Start),
            (10, 1000, End)])
        {
            foreach (var value in (double[])[least, Math.BitIncrement(least), Math.BitDecrement(most), most]) Assert.Single(OcrFormat.Read(Answer(line(value)), 400, 100));
            foreach (var value in (double[])[Math.BitDecrement(least), Math.BitIncrement(most), double.NaN, double.NegativeInfinity, double.PositiveInfinity]) Refused(Answer(line(value)));
        }
    }

    [Fact]
    public void A_character_is_1_to_255_bytes_of_UTF_8()
    {
        var longest = new string('a', 255);
        Assert.Equal(longest, OcrFormat.Read(Answer(Some with { Characters = [new(longest, 0, 1)] }), 400, 100)[0].Text);
        Refused(Answer(Some with { Characters = [new("", 0, 1)] }));
        var answer = Answer(Some with { Characters = [new("a", 0, 1)] });
        // The byte of the text: after version, lines, six values, characters and length.
        answer[1 + 4 + 6 * 8 + 4 + 1] = 0xFF;
        Refused(answer);
    }

    [Fact]
    public void No_more_lines_or_characters_than_allowed_or_than_were_sent()
    {
        // Zeros are a line that is in every range and has no characters.
        static byte[] Lines(uint claimed, int sent)
        {
            var answer = new byte[1 + 4 + sent * (6 * 8 + 4)];
            answer[0] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(1), claimed);
            return answer;
        }
        Assert.Equal(3000, OcrFormat.Read(Lines(3000, 3000), 400, 100).Count);
        Refused(Lines(3001, 3001));
        Refused(Lines(3001, 1));
        Refused(Lines(3000, 2999));

        static ReadLine Of(int characters) => Some with { Characters = [.. Enumerable.Repeat(new ReadCharacter("a", 0, 1), characters)] };
        Assert.Equal(10_000, OcrFormat.Read(Answer(Of(10_000)), 400, 100)[0].Characters.Count);
        Refused(Answer(Of(10_001)));
        foreach (var claimed in (uint[])[2, 10_000, 10_001, uint.MaxValue])
        {
            var answer = Answer(Of(1));
            BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(1 + 4 + 6 * 8), claimed);
            Refused(answer);
        }
    }

    // Simplified characters

    [Fact]
    public void A_character_that_is_also_traditional_is_left_as_it_is()
    {
        // In use in Taiwan as they are, though a simplified text means another character by them.
        const string both = "峰床秘群雇霉灶痴晒并么粽肴苧虱台后里面系干了于", simplified = "听儿坏扑与优体";
        const string forms = "峯牀祕羣僱黴竈癡曬並併麼糉餚薴蝨臺後裏麵係幹瞭於聽兒壞撲與優體";
        string[] characters = ["", .. (both + simplified + forms).Select(c => c.ToString())];
        var (traditional, only) = LineReader.Forms(characters);
        Assert.Equal(simplified, string.Concat(traditional.Keys.Order().Select(c => characters[c])));
        foreach (var form in "聽兒壞撲與優體") Assert.Contains(form.ToString(), only);
        // 苧 is also what the simplified 苎 stands for.
        foreach (var character in both.Replace("苧", "")) Assert.DoesNotContain(character.ToString(), only);
    }

    // Finding lines

    [Theory]
    [InlineData(1.25, 0.8, 0.3)]
    [InlineData(0.9, 1.1, -0.6)]
    [InlineData(1.25, 0.8, 0)]
    public void A_tilted_line_is_found_in_a_picture_of_other_proportions(double x, double y, double angle)
    {
        var small = new Box(100, 50, 400, 8, angle);
        var large = small.Stretch(x, y);
        // The ends of the line are where they are in the picture.
        foreach (var end in (double[])[-1, 0, 1])
        {
            var (fromX, fromY) = small.At(end * small.Width / 2, 0);
            var (toX, toY) = large.At(end * large.Width / 2, 0);
            Assert.Equal(fromX * x, toX, 9);
            Assert.Equal(fromY * y, toY, 9);
        }
        // The upper edge stays the upper edge: how far it is from the line, at a right angle.
        var (edgeX, edgeY) = small.At(0, -small.Height / 2);
        var (dx, dy) = (edgeX * x - large.X, edgeY * y - large.Y);
        Assert.Equal(large.Height / 2, Math.Abs(dy * Math.Cos(large.Angle) - dx * Math.Sin(large.Angle)), 9);
        if (angle == 0) Assert.Equal(new Box(100 * x, 50 * y, 400 * x, 8 * y, 0), large);
    }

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
