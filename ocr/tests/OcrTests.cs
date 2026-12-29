using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Fast.Sandbox;
using Microsoft.Win32.SafeHandles;
using Microsoft.ML.OnnxRuntime;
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

    /// <summary>Each line is where make-page.py put it, turned with the page.</summary>
    private static void AssertPlaces(IReadOnlyList<ReadLine> lines, int turns, Picture turned)
    {
        foreach (var (part, left, top, size) in ((string, double?, double, double)[])[
            ("設備清冊", 80, 40, 44), ("P037", null, 140, 28), ("P085", null, 200, 28), ("三日內", 80, 300, 28), ("Please", 80, 360, 28)])
        {
            var line = Assert.Single(lines, l => l.Text.Replace('O', '0').Contains(part, StringComparison.Ordinal));
            Assert.InRange(Math.IEEERemainder(line.Angle - turns * Math.PI / 2, 2 * Math.PI), -0.03, 0.03);
            // Back to the upright page, one quarter turn at a time.
            var (x, y, width, height) = (line.X, line.Y, (double)turned.Width, (double)turned.Height);
            for (var i = 0; i < turns; i++) (x, y, width, height) = (y, width - x, height, width);
            if (left is { } expected) Assert.InRange(x, expected - 25, expected + 10);
            Assert.InRange(y, top - 15, top + 15);
            Assert.InRange(line.Height, size * 0.9, size * 2);
            Assert.InRange(line.Width, size * 4, 1000 - 80);
        }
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
        AssertPlaces(lines, turns, picture);
        Assert.Equal(lines.Count, OcrFormat.Read(OcrFormat.Write(lines).AsSpan(4), picture.Width, picture.Height).Count);
    }

    /// <summary>As many pixels as are allowed, with the page five times as large in the upper part.</summary>
    [Fact]
    public void The_largest_picture_is_read()
    {
        using var reader = new PageReader(Parts());
        var page = Page();
        const int side = 5000, times = 5;
        var pixels = new byte[4 * side * side];
        pixels.AsSpan().Fill(255);
        for (var y = 0; y < page.Height * times; y++)
            for (var x = 0; x < page.Width * times; x++)
                page.Pixels.AsSpan((y / times * page.Width + x / times) * 4, 4).CopyTo(pixels.AsSpan((y * side + x) * 4));
        AssertPage(reader.Read(new Picture(pixels, side, side)));
    }

    [Fact]
    public void The_list_of_characters_has_to_fit_the_network()
    {
        Assert.Equal(["", "a", "b", " "], LineReader.Characters("a\r\nb", 4));
        foreach (var (list, classes) in ((string?, int)[])[(null, 4), ("a\nb", 3), ("a\nb", 5), ("a", -1)])
            Assert.Throws<InvalidDataException>(() => LineReader.Characters(list, classes));
    }

    [Fact]
    public void A_conversation()
    {
        using var reader = new PageReader(Parts());
        var white = Enumerable.Repeat((byte)255, 4 * 60 * 80).ToArray();
        // The longest and thinnest pictures that are allowed are read like any other.
        var thin = Enumerable.Repeat((byte)255, 4 * 10_000).ToArray();
        byte[] input = [.. OcrFormat.Head(1, 1), 0, 0, 0, 0, .. OcrFormat.Head(60, 80), .. white, .. OcrFormat.Head(10_000, 1), .. thin, .. OcrFormat.Head(1, 10_000), .. thin];
        var output = new MemoryStream();
        Assert.True(Conversation.Go(reader, new MemoryStream(input), output));
        Assert.Equal(Enumerable.Repeat(OcrFormat.Write([]), 5).SelectMany(a => a), output.ToArray());
        foreach (var bad in (byte[][])[input[..^1], [.. input, 1], new byte[8], [255, 255, 255, 255, 1, 0, 0, 0], [0x10, 0x27, 0, 0, 0x10, 0x27, 0, 0]])
            Assert.False(Conversation.Go(reader, new MemoryStream(bad), new MemoryStream()));
    }

    [Fact]
    public void On_Windows_the_package_leaves_the_loading_to_us()
    {
        var parts = Parts();
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only for Windows.");
            return;
        }
        using var reader = new PageReader(parts);
        Assert.True(OrtEnv.DisableDllImportResolver);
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
        // 128 characters of two bytes each: the byte of the length has no room for 256.
        Assert.Throws<ArgumentException>(() => OcrFormat.Write([Some with { Characters = [new(new string('é', 128), 0, 1)] }]));
    }

    /// <summary>Needs no reader: its answer lies in a file, where the pipe from it would be.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task A_wrong_answer_ends_the_reader()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Ending a reader calls Windows.");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        static FileStream Temporary() => new(Path.Combine(AppContext.BaseDirectory, "pipe-" + Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        var program = (Isolated)RuntimeHelpers.GetUninitializedObject(typeof(Isolated));
        using var answer = Temporary();
        // One byte, which is no version that there is.
        answer.Write([1, 0, 0, 0, 9]);
        answer.Position = 0;
        using var job = new SafeFileHandle(0, true);
        foreach (var (field, value) in new (string, object)[] { ("_input", Temporary()), ("_output", answer), ("_job", job), ("_process", new SafeWaitHandle(0, true)) })
            typeof(Isolated).GetField(field, hidden)!.SetValue(program, value);
        var reader = (PictureReader)typeof(PictureReader).GetConstructor(hidden, [typeof(Isolated)])!.Invoke([program]);
        Assert.Null(await reader.Read(new byte[4], 1, 1, TimeSpan.FromSeconds(30)));
        Assert.True(job.IsClosed);
    }

    /// <summary>The line of pack.ps1 that fills the licences of the reader, run on a folder that has files that stay out.</summary>
    [Fact]
    public void Hidden_and_dot_files_are_not_packed_with_the_licences()
    {
        var line = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "pack.ps1")).Single(l => l.StartsWith("Get-ChildItem -LiteralPath \"$PSScriptRoot/licenses\"", StringComparison.Ordinal));
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "packing-" + Path.GetRandomFileName())).FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "licenses"));
            Directory.CreateDirectory(Path.Combine(folder, "part", "licenses"));
            File.WriteAllText(Path.Combine(folder, "licenses", "seen.txt"), "a");
            var hidden = Path.Combine(folder, "licenses", ".hidden");
            File.WriteAllText(hidden, "b");
            // Elsewhere the point in front of the name hides it.
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(hidden, FileAttributes.Hidden);
                // There a point hides nothing, and a hidden file needs no point.
                File.WriteAllText(Path.Combine(folder, "licenses", ".DS_Store"), "c");
                var marked = Path.Combine(folder, "licenses", "marked.txt");
                File.WriteAllText(marked, "d");
                File.SetAttributes(marked, FileAttributes.Hidden);
            }
            var script = Path.Combine(folder, "try.ps1");
            File.WriteAllText(script, $"$ErrorActionPreference = 'Stop'\n$part = \"$PSScriptRoot/part\"\n{line}\n");
            using var run = Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script]))!;
            if (!run.WaitForExit(TimeSpan.FromMinutes(1)))
            {
                run.Kill(true);
                Assert.Fail("pwsh did not end.");
            }
            Assert.Equal(0, run.ExitCode);
            Assert.Equal(["seen.txt"], Directory.GetFiles(Path.Combine(folder, "part", "licenses")).Select(Path.GetFileName));
        }
        finally { Directory.Delete(folder, true); }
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

    [Fact]
    public void A_simplified_character_becomes_the_form_that_Taiwan_writes()
    {
        const string simplified = "为众伪启参坝妫娴沩滟绷缰腭药赝针钵鲇麺";
        const string taiwan = "為眾偽啟參壩媯嫻溈灩繃韁顎藥贗針缽鯰麵";
        // Forms that other places write, which the network knows as well. 蔘 also stands for 参, and 鍼 for 针.
        const string others = "爲衆僞啓蔘垻嬀嫺潙灧綳繮齶葯贋鍼鉢鮎麪";
        string[] characters = ["", .. (simplified + taiwan + others).Select(c => c.ToString())];
        var (traditional, only) = LineReader.Forms(characters);
        for (var i = 0; i < simplified.Length; i++)
            Assert.Equal([taiwan[i]], traditional[1 + i].Select(c => characters[c][0]).Distinct());
        foreach (var other in others) Assert.DoesNotContain(other.ToString(), only);
    }

    [Theory]
    // A shop sign with の, also twice, a long mark and a middle dot, or one other kana.
    [InlineData("優の良品", true)]
    [InlineData("の之のー・ｰ･", true)]
    [InlineData("阿給の店なな", true)]
    [InlineData("会議のお知らせ", false)]
    [InlineData("電話番号コピー", false)]
    [InlineData("ﾃﾚﾋﾞ", false)]
    public void Japanese_is_left_as_it_is(string kana, bool traditional)
    {
        ReadChar[] chars = [.. ("臺灣" + kana).Select(c => new ReadChar(c.ToString(), 0, 1, null))];
        Assert.Equal(traditional, PageReader.PrefersTraditional(chars, c => c is "臺" or "灣"));
    }

    [Theory]
    // 80 Chinese characters with a shop name, and then just enough and just too few kana for them.
    [InlineData("ラーメン", 40, true)]
    [InlineData("ラーメン", 30, false)]
    [InlineData("ラメ", 20, false)]
    [InlineData("ラメ", 21, true)]
    public void A_few_kana_on_a_long_page_do_not_make_it_Japanese(string kana, int words, bool traditional)
    {
        ReadChar[] chars = [.. (string.Concat(Enumerable.Repeat("臺灣", words)) + kana).Select(c => new ReadChar(c.ToString(), 0, 1, null))];
        Assert.Equal(traditional, PageReader.PrefersTraditional(chars, c => c is "臺" or "灣"));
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

    // Reading order

    /// <summary>A line 10 high, with its text as its name, on a page that lies on its side by so many quarter turns.</summary>
    private static ReadLine Placed((string Text, double X, double Y, double Width) line, int turns)
    {
        var (x, y) = (line.X + line.Width / 2, line.Y + 5);
        (x, y) = turns switch { 1 => (-y, x), 2 => (-x, -y), 3 => (y, -x), _ => (x, y) };
        return new(x - line.Width / 2, y - 5, line.Width, 10, 0, [new ReadCharacter(line.Text, 0, line.Width)], 1);
    }

    private static string Order(IEnumerable<(string Text, double X, double Y, double Width)> lines, int turns = 0) =>
        string.Concat(ReadingOrder.Sort([.. lines.Reverse().Select(l =>
        {
            var placed = Placed(l, turns);
            // The box starts at the corner that is the first after turning it with the page.
            var (sin, cos) = Math.SinCos(turns * Math.PI / 2);
            var (middleX, middleY) = (placed.X + placed.Width / 2, placed.Y + placed.Height / 2);
            return placed with
            {
                X = middleX - (placed.Width * cos - placed.Height * sin) / 2,
                Y = middleY - (placed.Width * sin + placed.Height * cos) / 2,
                Angle = turns * Math.PI / 2,
            };
        })], turns).Select(l => l.Text));

    /// <summary>Lines of one column, one below the other from the row given.</summary>
    private static IEnumerable<(string, double, double, double)> Column(string name, double x, double width, int from = 0, int rows = 5) =>
        Enumerable.Range(from, rows).Select(i => ($"{name}{i} ", x, 100 + i * 15.0, width));

    private static string Names(string name, int from = 0, int rows = 5) => string.Concat(Enumerable.Range(from, rows).Select(i => $"{name}{i} "));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Columns_are_read_one_after_the_other(int turns)
    {
        // Two, with a heading across the page.
        Assert.Equal("T " + Names("L") + Names("R"), Order([("T ", 50, 50, 420), .. Column("L", 50, 200), .. Column("R", 270, 200)], turns));
        // Three and four.
        Assert.Equal(Names("A") + Names("B") + Names("C"), Order([.. Column("A", 50, 130), .. Column("B", 200, 130), .. Column("C", 350, 130)], turns));
        Assert.Equal(Names("A") + Names("B") + Names("C") + Names("D"),
            Order([.. Column("A", 50, 100), .. Column("B", 170, 100), .. Column("C", 290, 100), .. Column("D", 410, 100)], turns));
        // A side column of 30 to 70, on either side.
        Assert.Equal(Names("S") + Names("M"), Order([.. Column("S", 50, 115), .. Column("M", 185, 280)], turns));
        Assert.Equal(Names("M") + Names("S"), Order([.. Column("M", 50, 280), .. Column("S", 350, 115)], turns));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_heading_parts_only_the_columns_that_it_spans(int turns)
    {
        // Over the second and third column, then over the first and second.
        Assert.Equal(Names("A", 0, 11) + Names("B") + Names("C") + "T " + Names("B", 6) + Names("C", 6),
            Order([.. Column("A", 50, 130, 0, 11), .. Column("B", 200, 130), .. Column("C", 350, 130), ("T ", 200, 175, 280),
                .. Column("B", 200, 130, 6), .. Column("C", 350, 130, 6)], turns));
        Assert.Equal(Names("A") + Names("B") + "T " + Names("A", 6) + Names("B", 6) + Names("C", 0, 11),
            Order([.. Column("A", 50, 130), .. Column("B", 200, 130), .. Column("C", 350, 130, 0, 11), ("T ", 50, 175, 280),
                .. Column("A", 50, 130, 6), .. Column("B", 200, 130, 6)], turns));
        // Over the whole page, between parts of three columns.
        Assert.Equal(Names("A") + Names("B") + Names("C") + "T " + Names("A", 6) + Names("B", 6) + Names("C", 6),
            Order([.. Column("A", 50, 130), .. Column("B", 200, 130), .. Column("C", 350, 130), ("T ", 50, 175, 430),
                .. Column("A", 50, 130, 6), .. Column("B", 200, 130, 6), .. Column("C", 350, 130, 6)], turns));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Tables_are_read_row_by_row(int turns)
    {
        var table = Enumerable.Range(0, 5).SelectMany(i => new[] { ($"L{i} ", 50.0, 100 + i * 15.0, 60.0), ($"R{i} ", 270.0, 102 + i * 15.0, 40.0), ($"E{i} ", 430.0, 98 + i * 15.0, 40.0) });
        Assert.Equal("L0 R0 E0 L1 R1 E1 L2 R2 E2 L3 R3 E3 L4 R4 E4 ", Order(table, turns));
        // Short cells that are all of one width are no column either.
        Assert.Equal("L0 R0 L1 R1 L2 R2 L3 R3 L4 R4 ", Order([.. Column("L", 50, 60), .. Column("R", 270, 60)], turns));
        // A short column beside running text.
        Assert.Equal("L0 R0 L1 R1 L2 R2 L3 R3 L4 R4 ", Order([.. Column("L", 50, 40), .. Column("R", 130, 300)], turns));
    }

    /// <summary>As many lines as the finder gives, placed so that there is much to try.</summary>
    [Fact]
    public void Many_lines_are_put_in_order_soon()
    {
        var random = new Random(1);
        (string, double, double, double)[][] pages =
        [
            // Many narrow columns: every place parts them, and no side is one column.
            [.. Enumerable.Range(0, 3000).Select(i => ("a", i % 30 * 100.0, i / 30 * 15.0, 90.0))],
            // Every line starts and ends elsewhere.
            [.. Enumerable.Range(0, 3000).Select(i => ("a", i * 10.0, i * 15.0, 100.0))],
            [.. Enumerable.Range(0, 3000).Select(i => ("a", random.Next(100) * 100 + random.NextDouble() * 10, i * 3.0, 80 + random.NextDouble() * 200))],
            // Columns whose widths halve, with a few lines across them.
            [.. Enumerable.Range(0, 3000).Select(i => i % 10 == 0 ? ("a", 0.0, i * 2.0, 4000.0) : ("a", 4000 - (4000 >> i % 6), i * 2.0, Math.Max(75, 3900 >> (i % 6 + 1))))],
        ];
        foreach (var page in pages)
        {
            var named = page.Select((line, i) => ($"{i:D4}", line.Item2, line.Item3, line.Item4)).ToArray();
            var clock = Stopwatch.StartNew();
            var order = Order(named);
            log.WriteLine($"{clock.ElapsedMilliseconds} ms");
            // Far above what it takes, so that only a search that grows out of bounds fails.
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 0.5);
            Assert.Equal(named.Select(l => l.Item1), order.Chunk(4).Select(c => new string(c)).Order(StringComparer.Ordinal));
        }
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
