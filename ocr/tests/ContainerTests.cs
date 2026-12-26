using System.Diagnostics;
using System.Runtime.Versioning;
using Fast.Sandbox;
using Xunit;

namespace Fast.Ocr.Tests;

/// <summary>
/// The real reader in both kinds of container. FAST_OCR names its folder; the launcher, fast_sandbox.dll, must be on the
/// path.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ContainerTests(ITestOutputHelper log)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static string Folder()
    {
        var folder = Environment.GetEnvironmentVariable("FAST_OCR");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "Needs Windows and FAST_OCR.");
        return Path.GetFullPath(folder);
    }

    // With no pictures, the only answer must be the ready message. Closing the input also tests a clean exit.
    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task ReadyThenEof(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr.Ready." + kind;
        byte[] ready = [5, 0, 0, 0, 1, 0, 0, 0, 0]; // Five bytes: version 1, zero lines.
        try
        {
            var clock = Stopwatch.StartNew();
            using var program = Isolated.Start(Path.Combine(folder, "FastOcr.exe"), name, kind, 2L << 30, folder);
            // Keep room for one more full pipe read so extra bytes cannot be discarded at the output limit.
            var outcome = await program.Exchange(ReadOnlyMemory<byte>.Empty, ready.Length + 64 * 1024, Patience);
            var code = outcome.Code is uint value ? $"0x{value:X8}" : "unavailable";
            log.WriteLine($"{kind}: exit {code} after {clock.ElapsedMilliseconds} ms, {outcome.Output.Length} bytes");
            Assert.Equal(0u, outcome.Code);
            Assert.True(outcome.Output.AsSpan().SequenceEqual(ready), "Expected just the version 1 ready message.");
        }
        finally { Isolated.Forget(name); }
    }

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task Reads(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr." + kind;
        var page = OcrTests.Page();
        var clock = Stopwatch.StartNew();
        try
        {
            using var reader = await PictureReader.Start(folder, name, kind);
            Assert.NotNull(reader);
            log.WriteLine($"{kind}: ready after {clock.ElapsedMilliseconds} ms");
            for (var i = 0; i < 2; i++)
            {
                clock.Restart();
                var lines = await reader.Read(page.Pixels, page.Width, page.Height, Patience);
                log.WriteLine($"{kind}: read in {clock.ElapsedMilliseconds} ms");
                Assert.NotNull(lines);
                OcrTests.AssertPage(lines);
            }
            // Too slow is the same as no answer, and ends the reader.
            Assert.Null(await reader.Read(page.Pixels, page.Width, page.Height, TimeSpan.FromMilliseconds(1)));
            Assert.Null(await reader.Read(page.Pixels, page.Width, page.Height, Patience));
        }
        finally { Isolated.Forget(name); }
    }
}
