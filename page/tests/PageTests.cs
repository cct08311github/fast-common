using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Fast.Sandbox;
using Xunit;

namespace Fast.Page.Tests;

/// <summary>FAST_PAGE names the reader. On Windows it runs in the container, elsewhere as an ordinary program.</summary>
public sealed class PageTests(ITestOutputHelper log)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private const int Side = 1000;

    /// <summary>A red square in the lower left quarter, a word in a font that is not in the file, and a comment as large as asked.</summary>
    private static byte[] Document(int extra, string font = "/Type1 /BaseFont /Helvetica") =>
        Document(extra, "1 0 0 rg 0 0 100 100 re f 0 g BT /F 40 Tf 20 140 Td (Hello) Tj ET", font);

    /// <param name="second">What a second page draws. It stands far from everything else, so that its data is read only for that page.</param>
    private static byte[] Document(int extra, string content, string font, string? second = null)
    {
        var parts = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>", $"<< /Type /Pages /Kids [3 0 R{(second is null ? "" : " 6 0 R")}] /Count {(second is null ? 1 : 2)} >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream", $"<< /Type /Font /Subtype {font} >>",
        };
        if (second is not null)
        {
            parts.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 7 0 R >>");
            parts.Add($"<< /Length {second.Length} >>\nstream\n{second}\nendstream");
        }
        var file = new StringBuilder("%PDF-1.7\n").Append('%').Append('x', extra).Append('\n');
        var places = new List<int>();
        var far = "%" + new string('x', 200_000) + "\n";
        for (var i = 0; i < parts.Count; i++)
        {
            if (i == 5) file.Append(far);
            places.Add(file.Length);
            file.Append($"{i + 1} 0 obj\n{parts[i]}\nendobj\n");
        }
        if (second is not null) file.Append(far);
        var table = file.Length;
        file.Append($"xref\n0 {parts.Count + 1}\n0000000000 65535 f \n");
        foreach (var place in places) file.Append($"{place:D10} 00000 n \n");
        return Encoding.ASCII.GetBytes(file.Append($"trailer << /Size {parts.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n").ToString());
    }

    private static string Reader()
    {
        var reader = Environment.GetEnvironmentVariable("FAST_PAGE");
        Assert.SkipWhen(string.IsNullOrEmpty(reader), "FAST_PAGE is not set.");
        return Path.GetFullPath(reader);
    }

    private sealed record Done;

    private async Task<bool> Talk(ContainerKind kind, byte[] document, Action<PageTalk> talk, IPageFonts? fonts = null)
    {
        bool Read(long at, Span<byte> target)
        {
            document.AsSpan((int)at, target.Length).CopyTo(target);
            return true;
        }
        var reader = Reader();
        if (OperatingSystem.IsWindows())
        {
            using var program = Isolated.Start(reader, "Fast.Test.Page." + kind, kind, 1L << 30, Path.GetDirectoryName(reader));
            return await program.Talk((input, output) =>
            {
                talk(new(input, output, document.Length, Read, fonts));
                return new Done();
            }, Patience) is not null;
        }
        using var ordinary = Process.Start(new ProcessStartInfo(reader) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        talk(new(ordinary.StandardInput.BaseStream, ordinary.StandardOutput.BaseStream, document.Length, Read, fonts));
        ordinary.StandardInput.Close();
        Assert.True(ordinary.WaitForExit(Patience));
        return ordinary.ExitCode == 0;
    }

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task Draws_a_page(ContainerKind kind)
    {
        var clock = Stopwatch.StartNew();
        var pixels = new byte[Side * Side * 4];
        using var fonts = OperatingSystem.IsWindows() ? new WindowsFonts() : null;
        Assert.True(await Talk(kind, Document(300_000), talk =>
        {
            Assert.Equal((new(1, 200, 200), default), talk.Open(null));
            log.WriteLine($"{kind}: open after {clock.Elapsed.TotalMilliseconds:0.0} ms");
            for (var i = 0; i < 3; i++)
            {
                Assert.Null(talk.Draw(new(0, 0, 0, Side, Side, Side, Side, 0), pixels));
                log.WriteLine($"{kind}: page after {clock.Elapsed.TotalMilliseconds:0.0} ms");
            }
            Assert.Equal(PageFailure.Page, talk.Draw(new(1, 0, 0, 1, 1, 1, 1, 0), new byte[4]));
            var large = new byte[3840 * 2160 * 4];
            clock.Restart();
            Assert.Null(talk.Draw(new(0, 0, 0, 3840, 2160, 3840, 3840, 0), large));
            log.WriteLine($"{kind}: 3840 × 2160 in {clock.Elapsed.TotalMilliseconds:0.0} ms");
        }, fonts));
        Assert.Equal((0, 0, 255), At(100, 900));
        Assert.Equal((255, 255, 255), At(900, 900));
        Assert.InRange(Dark(pixels), 2000, 40_000);

        (int Blue, int Green, int Red) At(int x, int y) => (pixels[(y * Side + x) * 4], pixels[(y * Side + x) * 4 + 1], pixels[(y * Side + x) * 4 + 2]);
    }

    /// <summary>How many points are dark where the word is.</summary>
    private static int Dark(byte[] pixels)
    {
        var dark = 0;
        for (var y = 100; y < 320; y++)
            for (var x = 100; x < 600; x++)
                if (pixels[(y * Side + x) * 4 + 2] < 64) dark++;
        return dark;
    }

    /// <summary>Gives the file that it has for every font, and keeps what it was asked for.</summary>
    private sealed class OneFont(byte[] file, int start) : IPageFonts
    {
        public readonly List<string> Asked = [];
        public int Taken;

        public (int Length, int Start)? Find(WantedFont wanted)
        {
            Asked.Add($"{Encoding.ASCII.GetString(wanted.Name)} {wanted.Weight} {wanted.Italic}");
            return (file.Length, start);
        }

        public bool Read(int at, Span<byte> target)
        {
            file.AsSpan(at, target.Length).CopyTo(target);
            Taken += target.Length;
            return true;
        }
    }

    [Fact]
    public async Task A_font_comes_from_the_other_side()
    {
        var file = (OperatingSystem.IsWindows() ? @"C:\Windows\Fonts\verdana.ttf" : "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
        Assert.SkipUnless(File.Exists(file), "There is no font to try it with.");
        var fonts = new OneFont(File.ReadAllBytes(file), 0);
        var (with, without) = (new byte[Side * Side * 4], new byte[Side * Side * 4]);
        var document = Document(0, "/TrueType /BaseFont /Unheard,Bold");
        void Draw(PageTalk talk, byte[] pixels)
        {
            Assert.NotNull(talk.Open(null).Pages);
            for (var i = 0; i < 2; i++) Assert.Null(talk.Draw(new(0, 0, 0, Side, Side, Side, Side, 0), pixels));
        }
        Assert.True(await Talk(ContainerKind.Strict, document, talk => Draw(talk, with), fonts));
        Assert.True(await Talk(ContainerKind.Strict, document, talk => Draw(talk, without)));
        log.WriteLine($"asked for {string.Join(", ", fonts.Asked)}; {fonts.Taken} bytes taken");
        Assert.Contains("Unheard", Assert.Single(fonts.Asked.Distinct()));
        Assert.InRange(Dark(with), 2000, 40_000);
        Assert.InRange(Dark(without), 2000, 40_000);
        Assert.NotEqual(with, without);
    }

    [Fact]
    public async Task A_font_of_a_collection_is_drawn()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only for Windows.");
            return;
        }
        using var fonts = new WindowsFonts();
        var found = fonts.Find(new() { Name = "MS Gothic"u8, Weight = 400, Italic = false, Charset = 128, Pitch = 0 });
        Assert.SkipWhen(found is null or { Start: 0 }, "There is no collection to try it with.");
        var (with, without) = (new byte[Side * Side * 4], new byte[Side * Side * 4]);
        var document = Document(0, "/TrueType /BaseFont /MS#20Gothic /Encoding /WinAnsiEncoding");
        foreach (var (pixels, some) in new[] { (with, fonts), (without, null) })
            Assert.True(await Talk(ContainerKind.Strict, document, talk =>
            {
                Assert.NotNull(talk.Open(null).Pages);
                Assert.Null(talk.Draw(new(0, 0, 0, Side, Side, Side, Side, 0), pixels));
            }, some));
        Assert.InRange(Dark(with), 1000, 40_000);
        Assert.NotEqual(with, without);
    }

    [Theory]
    [InlineData("Helvetica-Bold", 1, "Arial", true)]
    [InlineData("Courier", 1, "Courier New", true)]
    [InlineData("aRIAL", 0, "Arial", true)]
    [InlineData("No such font", 1, "", false)]
    [InlineData("No such font", 0, "", true)]
    public void Windows_finds_fonts(string name, int charset, string family, bool there)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only for Windows.");
            return;
        }
        using var fonts = new WindowsFonts();
        var found = fonts.Find(new() { Name = Encoding.ASCII.GetBytes(name), Weight = 400, Italic = false, Charset = charset, Pitch = 0 });
        Assert.Equal(there, found is not null);
        if (found is not { } font) return;
        var file = new byte[font.Length];
        Assert.True(fonts.Read(0, file));
        Assert.False(fonts.Read(font.Length - 1, new byte[2]));
        // The table of names of a font that is alone in its file.
        if (family.Length == 0 || font.Start != 0) return;
        for (var at = 12; ; at += 16)
        {
            if (!file.AsSpan(at, 4).SequenceEqual("name"u8)) continue;
            var (from, size) = (BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 8)), BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 12)));
            Assert.True(FontNames.Contains(file.AsSpan(from, size), Encoding.ASCII.GetBytes(family)));
            break;
        }
    }

    [Fact]
    public void A_harmful_table_of_names_harms_nothing()
    {
        // One record for Windows with the family "Arial", and then every number of it wrong in every way that matters.
        byte[] table = [0, 0, 0, 1, 0, 18, 0, 3, 0, 1, 4, 9, 0, 1, 0, 10, 0, 0, .. Encoding.BigEndianUnicode.GetBytes("Arial")];
        Assert.True(FontNames.Contains(table, "ARIAL"u8));
        Assert.False(FontNames.Contains(table, "Aria"u8));
        Assert.False(FontNames.Contains(table, ""u8));
        for (var at = 2; at < 18; at++)
        {
            for (var value = 0; value < 256; value++)
            {
                var wrong = table.ToArray();
                wrong[at] = (byte)value;
                FontNames.Contains(wrong, "Arial"u8);
            }
        }
        for (var length = 0; length < table.Length; length++) Assert.False(FontNames.Contains(table.AsSpan(0, length), "Arial"u8));
    }

    /// <summary>What a reader could ask for when a document has taken it over.</summary>
    [Theory]
    [InlineData("02 FFFFFFFFFFFFFFFF 01000000")]
    [InlineData("02 0000000000000000 0B000000")]
    [InlineData("02 0000000000000000 00000000")]
    [InlineData("04 00000000 01000000")]
    [InlineData("03 90010000 00 00000000 00000000 01 41 04 01000000 08000000")]
    [InlineData("03 90010000 00 00000000 00000000 01 41 04 FFFFFFFF 01000000")]
    [InlineData("03 90010000 00 00000000 00000000 01 41 04 00000000 FFFFFFFF")]
    [InlineData("06")]
    [InlineData("02 0000000000000000 01001000")]
    [InlineData("01 04")]
    [InlineData("01 05")]
    [InlineData("00 00000000 00004842 00004842")]
    [InlineData("00 41420F00 00004842 00004842")]
    [InlineData("00 01000000 0000C07F 00004842")]
    [InlineData("00 01000000 000048C2 00004842")]
    [InlineData("00 01000000 00004842 0000807F")]
    [InlineData("01 00")]
    public void What_does_not_follow_the_format_ends_the_talk(string answer)
    {
        using var output = new MemoryStream(Convert.FromHexString(answer.Replace(" ", "")));
        var talk = new PageTalk(new MemoryStream(), output, 10, (_, _) => true, new OneFont(new byte[8], 0));
        Assert.Throws<WrongPageAnswerException>(() => talk.Open(null));
    }

    [Theory]
    [InlineData("05 05")]
    [InlineData("05 02 0000000000000000 01000000")]
    [InlineData("01 01")]
    public void A_reader_that_does_not_stop_ends_the_talk(string answer)
    {
        using var output = new MemoryStream(Convert.FromHexString(answer.Replace(" ", "")));
        var talk = new PageTalk(new MemoryStream(), output, 10, (_, _) => true);
        Assert.Throws<WrongPageAnswerException>(() => talk.Draw(new(0, 0, 0, 1, 1, 1, 1, 0), new byte[4], new CancellationToken(true)));
    }

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task Stops_a_page_that_is_no_longer_wanted(ContainerKind kind)
    {
        var content = new StringBuilder();
        for (var i = 0; i < 300_000; i++) content.Append($"{i % 200} {i / 200 % 200} 30 30 re f\n");
        var pixels = new byte[Side * Side * 4];
        var part = new PagePart(0, 0, 0, Side, Side, Side, Side, 0);
        var next = new byte[Side * Side * 4];
        Assert.True(await Talk(kind, Document(0, content.ToString(), "/Type1 /BaseFont /Helvetica", "1 0 0 rg 0 0 100 100 re f"), talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            // The first time the page is read as well, which does not stop.
            var clock = Stopwatch.StartNew();
            Assert.Null(talk.Draw(part, pixels));
            var whole = clock.Elapsed;
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            clock.Restart();
            Assert.Equal(PageFailure.Stopped, talk.Draw(part, pixels, stop.Token));
            log.WriteLine($"{kind}: whole {whole.TotalMilliseconds:0.0} ms, stopped after {clock.Elapsed.TotalMilliseconds:0.0} ms");
            // Another page, whose data has not been read yet: the reader must ask for it again.
            Assert.Null(talk.Draw(part with { Page = 1 }, next));
        }));
        Assert.Equal((0, 0, 255), (next[(900 * Side + 100) * 4], next[(900 * Side + 100) * 4 + 1], next[(900 * Side + 100) * 4 + 2]));
    }

    [Fact]
    public async Task Refuses_a_page_that_is_too_large()
    {
        var document = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Document(0)).Replace("[0 0 200 200]", "[0 0 2e7 200]").Replace("2e7", "20000000"));
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.Equal(PageFailure.Damaged, talk.Open(null).Failure);
            Assert.Equal(PageFailure.Damaged, talk.Open(null).Failure);
        }));
    }

    [Fact]
    public async Task Refuses_what_is_no_document()
    {
        await Talk(ContainerKind.Strict, Encoding.ASCII.GetBytes("nothing"), talk => Assert.Equal(PageFailure.Damaged, talk.Open(null).Failure));
    }
}
