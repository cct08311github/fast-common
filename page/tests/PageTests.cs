using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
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
    private static byte[] Document(int extra, string content, string font, string? second = null, string? password = null)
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
        var trailer = "";
        if (password is not null) trailer = Protect(parts, password);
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
        return Encoding.Latin1.GetBytes(file.Append($"trailer << /Size {parts.Count + 1} /Root 1 0 R{trailer} >>\nstartxref\n{table}\n%%EOF\n").ToString());
    }

    /// <summary>
    /// The oldest protection of PDF, on the first content, with the password to open the file. Returns what the trailer
    /// needs for it. A character of a part stands for one byte.
    /// </summary>
    private static string Protect(List<string> parts, string password)
    {
        byte[] pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
        byte[] id = new byte[16], allowed = [0xFC, 0xFF, 0xFF, 0xFF];
        byte[] padded = [.. Encoding.Latin1.GetBytes(password), .. pad];
        padded = padded[..32];
        var owner = Rc4(MD5.HashData(padded)[..5], padded);
        var key = MD5.HashData([.. padded, .. owner, .. allowed, .. id])[..5];
        var content = parts[3];
        var (from, to) = (content.IndexOf("stream\n", StringComparison.Ordinal) + 7, content.LastIndexOf("\nendstream", StringComparison.Ordinal));
        var secret = Rc4(MD5.HashData([.. key, 4, 0, 0, 0, 0])[..10], Encoding.Latin1.GetBytes(content[from..to]));
        parts[3] = content[..from] + Encoding.Latin1.GetString(secret) + content[to..];
        parts.Add($"<< /Filter /Standard /V 1 /R 2 /P -4 /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(Rc4(key, pad))}> >>");
        return $" /Encrypt {parts.Count} 0 R /ID [<{Convert.ToHexString(id)}> <{Convert.ToHexString(id)}>]";

        static byte[] Rc4(byte[] key, byte[] data)
        {
            var state = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + state[i] + key[i % key.Length]) & 255;
                (state[i], state[j]) = (state[j], state[i]);
            }
            var result = data.ToArray();
            for (int n = 0, i = 0, j = 0; n < result.Length; n++)
            {
                i = (i + 1) & 255;
                j = (j + state[i]) & 255;
                (state[i], state[j]) = (state[j], state[i]);
                result[n] ^= state[(state[i] + state[j]) & 255];
            }
            return result;
        }
    }

    private static string Reader()
    {
        var reader = Environment.GetEnvironmentVariable("FAST_PAGE");
        Assert.SkipWhen(string.IsNullOrEmpty(reader), "FAST_PAGE is not set.");
        return Path.GetFullPath(reader);
    }

    private sealed record Done;

    /// <param name="refuse">Whether the program cannot give these bytes.</param>
    /// <param name="length">What the reader is told, when that is not the truth.</param>
    private async Task<bool> Talk(ContainerKind kind, byte[] document, Action<PageTalk> talk, IPageFonts? fonts = null, Func<long, int, bool>? refuse = null, long? length = null)
    {
        bool Read(long at, Span<byte> target)
        {
            if (refuse?.Invoke(at, target.Length) == true) return false;
            document.AsSpan((int)at, target.Length).CopyTo(target);
            return true;
        }
        var reader = Reader();
        if (OperatingSystem.IsWindows())
        {
            using var program = Isolated.Start(reader, "Fast.Test.Page." + kind, kind, 1L << 30, Path.GetDirectoryName(reader));
            return await program.Talk((input, output) =>
            {
                talk(new(input, output, length ?? document.Length, Read, fonts));
                return new Done();
            }, Patience) is not null;
        }
        using var ordinary = Process.Start(new ProcessStartInfo(reader) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        // There is no container here to end a reader that does not answer.
        try
        {
            await Task.Run(() => talk(new(ordinary.StandardInput.BaseStream, ordinary.StandardOutput.BaseStream, length ?? document.Length, Read, fonts))).WaitAsync(Patience);
            ordinary.StandardInput.Close();
            Assert.True(ordinary.WaitForExit(Patience));
            return ordinary.ExitCode == 0;
        }
        finally
        {
            if (!ordinary.HasExited) ordinary.Kill();
        }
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
            var first = new byte[pixels.Length];
            for (var i = 0; i < 3; i++)
            {
                Assert.Null(talk.Draw(new(0, 0, 0, Side, Side, Side, Side, 0), pixels));
                if (i == 0) pixels.CopyTo(first, 0);
                else Assert.True(first.AsSpan().SequenceEqual(pixels), "The same page looks different.");
                log.WriteLine($"{kind}: page after {clock.Elapsed.TotalMilliseconds:0.0} ms");
            }
            Assert.Equal(PageFailure.Page, talk.Draw(new(1, 0, 0, 1, 1, 1, 1, 0), new byte[4]));
            var large = new byte[3840 * 2160 * 4];
            clock.Restart();
            Assert.Null(talk.Draw(new(0, 0, 0, 3840, 2160, 3840, 3840, 0), large));
            log.WriteLine($"{kind}: 3840 × 2160 in {clock.Elapsed.TotalMilliseconds:0.0} ms");
            // The upper part of a page of 3840 × 3840: the square begins at 1920 and fills the left half below it.
            Assert.Equal((0, 0, 255), Color(large, 3840, 100, 2100));
            Assert.Equal((255, 255, 255), Color(large, 3840, 3000, 2100));
            Assert.Equal((255, 255, 255), Color(large, 3840, 100, 1800));
        }, fonts));
        Assert.Equal((0, 0, 255), At(100, 900));
        Assert.Equal((255, 255, 255), At(900, 900));
        Assert.InRange(Dark(pixels), 2000, 40_000);

        (int Blue, int Green, int Red) At(int x, int y) => Color(pixels, Side, x, y);
    }

    private static (int Blue, int Green, int Red) Color(byte[] pixels, int width, int x, int y) =>
        (pixels[(y * width + x) * 4], pixels[(y * width + x) * 4 + 1], pixels[(y * width + x) * 4 + 2]);

    private static readonly PagePart Whole = new(0, 0, 0, Side, Side, Side, Side, 0);

    [Fact]
    public async Task A_protected_document_needs_its_password()
    {
        var pixels = new byte[Side * Side * 4];
        var document = Document(0, "1 0 0 rg 0 0 100 100 re f", "/Type1 /BaseFont /Helvetica", password: "open sesame");
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.Equal(PageFailure.Password, talk.Open(null).Failure);
            Assert.Equal(PageFailure.Password, talk.Open("open barley").Failure);
            Assert.NotNull(talk.Open("open sesame").Pages);
            Assert.Null(talk.Draw(Whole, pixels));
        }));
        Assert.Equal((0, 0, 255), Color(pixels, Side, 100, 900));
        Assert.Equal((255, 255, 255), Color(pixels, Side, 900, 100));
    }

    [Fact]
    public async Task A_password_of_other_letters_or_of_great_length_does_no_harm()
    {
        var document = Document(0, "0 g", "/Type1 /BaseFont /Helvetica", password: "caf\u00e9");
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.Equal(PageFailure.Password, talk.Open("\u5bc6\u78bc").Failure);
            // The most that its length in front can say, and one more, of which nothing is sent.
            Assert.Equal(PageFailure.Password, talk.Open(new string('x', ushort.MaxValue)).Failure);
            Assert.Throws<OverflowException>(() => talk.Open(new string('x', ushort.MaxValue + 1)));
            Assert.NotNull(talk.Open("caf\u00e9").Pages);
        }));
    }

    [Fact]
    public async Task A_document_with_a_protection_that_is_not_known_stays_locked()
    {
        var file = Encoding.Latin1.GetString(Document(0, "0 g", "/Type1 /BaseFont /Helvetica", password: "open sesame"));
        var document = Encoding.Latin1.GetBytes(file.Replace("/Filter /Standard", "/Filter /Unheard_"));
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.Equal(PageFailure.Locked, talk.Open(null).Failure);
            Assert.Equal(PageFailure.Locked, talk.Open("open sesame").Failure);
        }));
    }

    [Theory]
    [InlineData(uint.MaxValue + 1L, PageFailure.TooLarge)]
    [InlineData(0L, PageFailure.Damaged)]
    public async Task A_length_that_PDFium_cannot_take_is_refused(long length, PageFailure failure)
    {
        var asked = false;
        Assert.True(await Talk(ContainerKind.Strict, Document(0), talk => Assert.Equal(failure, talk.Open(null).Failure), refuse: (_, _) => asked = true, length: length));
        Assert.False(asked);
    }

    /// <summary>The reader keeps 64 MiB of what it has read, so of a longer page it asks for some parts again.</summary>
    [Fact]
    public async Task A_document_longer_than_what_is_kept_is_asked_for_again()
    {
        var content = "%" + new string('x', 66 << 20) + "\n1 0 0 rg 0 0 100 100 re f";
        var document = Document(0, content, "/Type1 /BaseFont /Helvetica", "0 g");
        var asked = new List<long>();
        var pixels = new byte[Side * Side * 4];
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            foreach (var page in (int[])[0, 1, 0]) Assert.Null(talk.Draw(Whole with { Page = page }, pixels));
        }, refuse: (at, _) =>
        {
            asked.Add(at);
            return false;
        }));
        Assert.Equal((0, 0, 255), Color(pixels, Side, 100, 900));
        Assert.True(asked.Count > 1024, $"{asked.Count} parts asked for");
        Assert.NotEqual(asked.Count, asked.Distinct().Count());
    }

    /// <summary>The square is in the lower left quarter of the page as it is.</summary>
    [Theory]
    [InlineData(0, 250, 750)]
    [InlineData(1, 250, 250)]
    [InlineData(2, 750, 250)]
    [InlineData(3, 750, 750)]
    public async Task Turns_a_page(byte turns, int x, int y)
    {
        var pixels = new byte[Side * Side * 4];
        Assert.True(await Talk(ContainerKind.Strict, Document(0, "1 0 0 rg 0 0 100 100 re f", "/Type1 /BaseFont /Helvetica"), talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            Assert.Null(talk.Draw(Whole with { Turns = turns }, pixels));
        }));
        foreach (var (atX, atY) in ((int, int)[])[(250, 250), (750, 250), (250, 750), (750, 750)])
            Assert.Equal(atX == x && atY == y ? (0, 0, 255) : (255, 255, 255), Color(pixels, Side, atX, atY));
    }

    [Fact]
    public async Task Draws_a_part_from_its_corner()
    {
        const int half = Side / 2;
        var (left, right) = (new byte[half * half * 4], new byte[half * half * 4]);
        Assert.True(await Talk(ContainerKind.Strict, Document(0, "1 0 0 rg 0 0 100 100 re f", "/Type1 /BaseFont /Helvetica"), talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            Assert.Null(talk.Draw(new(0, 0, half, half, half, Side, Side, 0), left));
            Assert.Null(talk.Draw(new(0, half, half, half, half, Side, Side, 0), right));
        }));
        foreach (var (x, y) in ((int, int)[])[(5, 5), (half - 5, half - 5)])
        {
            Assert.Equal((0, 0, 255), Color(left, half, x, y));
            Assert.Equal((255, 255, 255), Color(right, half, x, y));
        }
    }

    /// <summary>A second page whose content ends far behind its start, so that a part of it can be refused alone.</summary>
    [Fact]
    public async Task A_page_with_bytes_that_cannot_be_read_is_not_drawn()
    {
        const int block = 64 * 1024;
        var second = "%" + new string('x', 100_000) + "\n1 0 0 rg 0 0 100 100 re f";
        var document = Document(0, "0 g", "/Type1 /BaseFont /Helvetica", second);
        var text = Encoding.Latin1.GetString(document);
        var gone = text.IndexOf("1 0 0 rg", StringComparison.Ordinal) / block;
        Assert.NotEqual(gone, text.IndexOf("6 0 obj", StringComparison.Ordinal) / block);
        var there = false;
        var pixels = new byte[Side * Side * 4];
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            Assert.Equal(PageFailure.Page, talk.Draw(Whole with { Page = 1 }, pixels));
            there = true;
            // Nothing is kept of the failed attempt.
            Assert.Null(talk.Draw(Whole with { Page = 1 }, pixels));
        }, refuse: (at, _) => !there && at == gone * (long)block));
        Assert.Equal((0, 0, 255), Color(pixels, Side, 100, 900));
    }

    /// <summary>PDFium repairs a file whose table it cannot read, which would hide that something is missing.</summary>
    [Fact]
    public async Task A_document_with_bytes_that_cannot_be_read_does_not_open()
    {
        const int block = 64 * 1024;
        var document = Document(300_000);
        var refused = false;
        var pixels = new byte[Side * Side * 4];
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.Equal(PageFailure.Damaged, talk.Open(null).Failure);
            Assert.NotNull(talk.Open(null).Pages);
            Assert.Null(talk.Draw(Whole, pixels));
        }, refuse: (at, _) =>
        {
            if (refused || at != (document.Length - 1) / block * block) return false;
            return refused = true;
        }));
        Assert.True(refused);
        Assert.Equal((0, 0, 255), Color(pixels, Side, 100, 900));
    }

    [Fact]
    public async Task A_page_with_a_font_that_cannot_be_read_is_not_drawn()
    {
        var file = (OperatingSystem.IsWindows() ? @"C:\Windows\Fonts\verdana.ttf" : "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
        Assert.SkipUnless(File.Exists(file), "There is no font to try it with.");
        var fonts = new OneFont(File.ReadAllBytes(file), 0) { Gone = true };
        var pixels = new byte[Side * Side * 4];
        Assert.True(await Talk(ContainerKind.Strict, Document(0, "/TrueType /BaseFont /Unheard,Bold"), talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            Assert.Equal(PageFailure.Page, talk.Draw(Whole, pixels));
            fonts.Gone = false;
            Assert.Null(talk.Draw(Whole, pixels));
        }, fonts));
        Assert.InRange(Dark(pixels), 2000, 40_000);
    }

    [Fact]
    public async Task A_document_that_cannot_be_loaded_anew_is_loaded_for_a_later_page()
    {
        var file = (OperatingSystem.IsWindows() ? @"C:\Windows\Fonts\verdana.ttf" : "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
        Assert.SkipUnless(File.Exists(file), "There is no font to try it with.");
        var fonts = new OneFont(File.ReadAllBytes(file), 0);
        // Longer than what the reader keeps, so that loading it anew has to ask for bytes again.
        var content = "%" + new string('x', 66 << 20) + "\nBT /F 40 Tf 20 140 Td (Hello) Tj ET";
        var document = Document(0, content, "/TrueType /BaseFont /Unheard,Bold");
        var (expected, pixels) = (new byte[Side * Side * 4], new byte[Side * Side * 4]);
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            Assert.Null(talk.Draw(Whole, expected));
        }, fonts));
        var (gone, refused) = (false, 0);
        fonts.Gone = true;
        Assert.True(await Talk(ContainerKind.Strict, document, talk =>
        {
            Assert.NotNull(talk.Open(null).Pages);
            // The font does not come, so the next page needs the document loaded anew, which does not work either.
            Assert.Equal(PageFailure.Page, talk.Draw(Whole, pixels));
            (fonts.Gone, gone) = (false, true);
            Assert.Equal(PageFailure.Page, talk.Draw(Whole, pixels));
            Assert.NotEqual(0, refused);
            gone = false;
            // What was loaded without the font is not what is drawn now.
            Assert.Null(talk.Draw(Whole, pixels));
        }, fonts, refuse: (_, _) =>
        {
            if (gone) refused++;
            return gone;
        }));
        Assert.Equal(expected, pixels);
    }

    /// <summary>A reader that asks for bytes, followed by an answer that would fit a question of its own.</summary>
    [Fact]
    public void A_talk_that_has_thrown_is_not_used_again()
    {
        byte[] asks = [(byte)Say.BytesPlease, .. new byte[8], 1, 0, 0, 0];
        byte[] answers = [(byte)Say.Failure, (byte)PageFailure.Damaged];
        foreach (var first in (Action<PageTalk>[])[talk => talk.Open(null), talk => talk.Draw(new(0, 0, 0, 1, 1, 1, 1, 0), new byte[4])])
        {
            var talk = new PageTalk(new MemoryStream(), new MemoryStream([.. asks, .. answers]), 1, (_, _) => throw new TimeoutException());
            Assert.Throws<TimeoutException>(() => first(talk));
            Assert.Throws<InvalidOperationException>(() => talk.Open(null));
            Assert.Throws<InvalidOperationException>(() => talk.Draw(new(0, 0, 0, 1, 1, 1, 1, 0), new byte[4]));
        }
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
        public bool Gone;

        public (int Length, int Start)? Find(WantedFont wanted)
        {
            Asked.Add($"{Encoding.ASCII.GetString(wanted.Name)} {wanted.Weight} {wanted.Italic}");
            return (file.Length, start);
        }

        public bool Read(int at, Span<byte> target)
        {
            if (Gone) return false;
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

    /// <summary>The same font with its tables moved back, so that they come only with later requests.</summary>
    private static byte[] MovedBack(byte[] font, int by)
    {
        var tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var head = 12 + tables * 16;
        byte[] moved = [.. font.AsSpan(0, head), .. new byte[by], .. font.AsSpan(head)];
        for (var i = 0; i < tables; i++)
        {
            var at = moved.AsSpan(12 + i * 16 + 8, 4);
            BinaryPrimitives.WriteUInt32BigEndian(at, BinaryPrimitives.ReadUInt32BigEndian(at) + (uint)by);
        }
        return moved;
    }

    [Fact]
    public async Task A_font_longer_than_one_request_comes_in_parts()
    {
        var path = (OperatingSystem.IsWindows() ? @"C:\Windows\Fonts\verdana.ttf" : "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
        Assert.SkipUnless(File.Exists(path), "There is no font to try it with.");
        var file = File.ReadAllBytes(path);
        var longer = MovedBack(file, PageTalk.MostBytes * 3 / 2);
        var (small, large) = (new OneFont(file, 0), new OneFont(longer, 0));
        var (expected, pixels) = (new byte[Side * Side * 4], new byte[Side * Side * 4]);
        var document = Document(0, "/TrueType /BaseFont /Unheard,Bold");
        foreach (var (fonts, target) in new[] { (small, expected), (large, pixels) })
            Assert.True(await Talk(ContainerKind.Strict, document, talk =>
            {
                Assert.NotNull(talk.Open(null).Pages);
                Assert.Null(talk.Draw(Whole, target));
            }, fonts));
        Assert.True(large.Taken >= longer.Length, $"{large.Taken} of {longer.Length} bytes");
        Assert.InRange(Dark(pixels), 2000, 40_000);
        Assert.Equal(expected, pixels);
    }

    /// <summary>Runs on a thread of its own, which has ended when this returns.</summary>
    private static void OnAThread(Action action)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { failed = e; }
        });
        thread.Start();
        thread.Join();
        Assert.Null(failed);
    }

    [Fact]
    public void Windows_fonts_outlive_the_threads_that_use_them()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only for Windows.");
            return;
        }
        UseFontsAcrossThreads();
    }

    [SupportedOSPlatform("windows")]
    private static void UseFontsAcrossThreads()
    {
        static WantedFont Arial() => new() { Name = "Arial"u8, Weight = 400, Italic = false, Charset = 1, Pitch = 0 };
        using var here = new WindowsFonts();
        var expected = here.Find(Arial());
        Assert.NotNull(expected);
        var bytes = new byte[expected.Value.Length];
        Assert.True(here.Read(0, bytes));
        WindowsFonts? fonts = null;
        OnAThread([SupportedOSPlatform("windows")] () => fonts = new WindowsFonts());
        using (fonts)
        {
            (int Length, int Start)? found = null;
            OnAThread([SupportedOSPlatform("windows")] () => found = fonts!.Find(Arial()));
            Assert.Equal(expected, found);
            var read = new byte[bytes.Length];
            Assert.True(fonts!.Read(0, read));
            Assert.Equal(bytes, read);
        }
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
    [InlineData("01 04")]
    [InlineData("01 05")]
    [InlineData("00 00000000 00004842 00004842")]
    [InlineData("00 41420F00 00004842 00004842")]
    [InlineData("00 01000000 0000C07F 00004842")]
    [InlineData("00 01000000 000048C2 00004842")]
    [InlineData("00 01000000 00004842 0000807F")]
    // One more than the most points of a side.
    [InlineData("00 01000000 8196184B 00004842")]
    [InlineData("00 01000000 00004842 8196184B")]
    [InlineData("01 00")]
    public void What_does_not_follow_the_format_ends_the_talk(string answer)
    {
        using var output = new MemoryStream(Convert.FromHexString(answer.Replace(" ", "")));
        var talk = new PageTalk(new MemoryStream(), output, 10, (_, _) => true, new OneFont(new byte[8], 0));
        Assert.Throws<WrongPageAnswerException>(() => talk.Open(null));
    }

    // A document and a font that are larger than what one request may ask for.
    [Theory]
    [InlineData("02 0000000000000000 00001000", true)]
    [InlineData("02 0000000000000000 01001000", false)]
    [InlineData("03 90010000 00 00000000 00000000 01 41 04 00000000 00001000", true)]
    [InlineData("03 90010000 00 00000000 00000000 01 41 04 00000000 01001000", false)]
    public void One_request_asks_for_at_most_so_many_bytes(string request, bool allowed)
    {
        // A page of the most points of a side follows.
        using var output = new MemoryStream(Convert.FromHexString((request + "00 40420F00 8096184B 8096184B").Replace(" ", "")));
        var talk = new PageTalk(new MemoryStream(), output, 2 * PageTalk.MostBytes, (_, _) => true, new OneFont(new byte[2 * PageTalk.MostBytes], 0));
        if (allowed) Assert.Equal((new(PageTalk.MostPages, PageTalk.MostPoints, PageTalk.MostPoints), default), talk.Open(null));
        else Assert.Throws<WrongPageAnswerException>(() => talk.Open(null));
    }

    [Theory]
    [InlineData("01 05")]
    [InlineData("05 01 05")]
    public void A_reader_that_stops_unasked_ends_the_talk(string answer)
    {
        using var output = new MemoryStream(Convert.FromHexString(answer.Replace(" ", "")));
        var talk = new PageTalk(new MemoryStream(), output, 10, (_, _) => true);
        Assert.Throws<WrongPageAnswerException>(() => talk.Draw(new(0, 0, 0, 1, 1, 1, 1, 0), new byte[4]));
    }

    [Fact]
    public void A_reader_may_stop_when_it_is_asked_to()
    {
        using var output = new MemoryStream([5, 1, 5]);
        var talk = new PageTalk(new MemoryStream(), output, 10, (_, _) => true);
        Assert.Equal(PageFailure.Stopped, talk.Draw(new(0, 0, 0, 1, 1, 1, 1, 0), new byte[4], new CancellationToken(true)));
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
        var (next, again) = (new byte[Side * Side * 4], new byte[Side * Side * 4]);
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
            // The page that was stopped is drawn again, all of it.
            Assert.Null(talk.Draw(part, again));
            Assert.True(pixels.AsSpan().SequenceEqual(again), "The page looks different after it was stopped.");
            // Another page, whose data has not been read yet: the reader must ask for it again.
            Assert.Null(talk.Draw(part with { Page = 1 }, next));
        }));
        Assert.Equal((0, 0, 255), (next[(900 * Side + 100) * 4], next[(900 * Side + 100) * 4 + 1], next[(900 * Side + 100) * 4 + 2]));
    }

    [Fact]
    public void A_picture_that_comes_after_the_stop_is_dropped()
    {
        // More than one block of the talk. After the stop the reader sends the picture anyway, and then draws again.
        var part = new PagePart(0, 0, 0, 200, 100, 200, 100, 0);
        var sent = Enumerable.Repeat((byte)7, 200 * 100 * 4).ToArray();
        using var output = new MemoryStream([(byte)Say.StillWanted, (byte)Say.Answer, .. sent, (byte)Say.Answer, .. sent]);
        using var input = new MemoryStream();
        var talk = new PageTalk(input, output, 1, (_, _) => false);
        var pixels = new byte[sent.Length];
        Assert.Equal(PageFailure.Stopped, talk.Draw(part, pixels, new CancellationToken(true)));
        Assert.Equal(0, input.ToArray()[^1]);
        Assert.All(pixels, b => Assert.Equal(0, b));
        Assert.Null(talk.Draw(part, pixels));
        Assert.Equal(sent, pixels);
        Assert.Equal(output.Length, output.Position);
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
        Assert.True(await Talk(ContainerKind.Strict, Encoding.ASCII.GetBytes("nothing"), talk => Assert.Equal(PageFailure.Damaged, talk.Open(null).Failure)));
    }
}
