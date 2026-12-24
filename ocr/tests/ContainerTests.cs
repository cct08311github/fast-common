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

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task Reads(ContainerKind kind)
    {
        var folder = Environment.GetEnvironmentVariable("FAST_OCR");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "Needs Windows and FAST_OCR.");
        var name = "Fast.Test.Ocr." + kind;
        var page = OcrTests.Page();
        var clock = Stopwatch.StartNew();
        using (var reader = await PictureReader.Start(Path.GetFullPath(folder), name, kind))
        {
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
        Isolated.Forget(name);
    }
}
