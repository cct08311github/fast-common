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
    private static byte[] Document(int extra)
    {
        const string content = "1 0 0 rg 0 0 100 100 re f 0 g BT /F 40 Tf 20 140 Td (Hello) Tj ET";
        var parts = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var file = new StringBuilder("%PDF-1.7\n").Append('%').Append('x', extra).Append('\n');
        var places = new List<int>();
        for (var i = 0; i < parts.Length; i++)
        {
            places.Add(file.Length);
            file.Append($"{i + 1} 0 obj\n{parts[i]}\nendobj\n");
        }
        var table = file.Length;
        file.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var place in places) file.Append($"{place:D10} 00000 n \n");
        return Encoding.ASCII.GetBytes(file.Append($"trailer << /Size 6 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n").ToString());
    }

    private static string Reader()
    {
        var reader = Environment.GetEnvironmentVariable("FAST_PAGE");
        Assert.SkipWhen(string.IsNullOrEmpty(reader), "FAST_PAGE is not set.");
        return Path.GetFullPath(reader);
    }

    private sealed record Done;

    private async Task<bool> Talk(ContainerKind kind, byte[] document, Action<PageTalk> talk)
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
                talk(new(input, output, document.Length, Read));
                return new Done();
            }, Patience) is not null;
        }
        using var ordinary = Process.Start(new ProcessStartInfo(reader) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        talk(new(ordinary.StandardInput.BaseStream, ordinary.StandardOutput.BaseStream, document.Length, Read));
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
            log.WriteLine($"{kind}: marks {Encoding.ASCII.GetString(large, 0, Array.IndexOf(large, (byte)10))}");
            log.WriteLine($"{kind}: 3840 × 2160 in {clock.Elapsed.TotalMilliseconds:0.0} ms");
        }));
        Assert.Equal((0, 0, 255), At(100, 900));
        Assert.Equal((255, 255, 255), At(900, 900));
        // The word: some points in this area are dark.
        var dark = 0;
        for (var y = 100; y < 320; y++)
            for (var x = 100; x < 600; x++)
                if (At(x, y).Red < 64) dark++;
        Assert.InRange(dark, 2000, 40_000);

        (int Blue, int Green, int Red) At(int x, int y) => (pixels[(y * Side + x) * 4], pixels[(y * Side + x) * 4 + 1], pixels[(y * Side + x) * 4 + 2]);
    }

    [Fact]
    public async Task Refuses_what_is_no_document()
    {
        await Talk(ContainerKind.Strict, Encoding.ASCII.GetBytes("nothing"), talk => Assert.Equal(PageFailure.Damaged, talk.Open(null).Failure));
    }
}
