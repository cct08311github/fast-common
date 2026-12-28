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
        Assert.SkipWhen(!OperatingSystem.IsWindows() || string.IsNullOrEmpty(folder), "Needs Windows and FAST_OCR.");
        return Path.GetFullPath(folder);
    }

    /// <summary>The first answer: five bytes, version 1, no lines.</summary>
    private static readonly byte[] Ready = [5, 0, 0, 0, 1, 0, 0, 0, 0];

    /// <summary>Starts the reader, gives it all the input at once and waits for its end.</summary>
    private static async Task<Outcome> Run(string folder, string name, ContainerKind kind, byte[] input)
    {
        using var program = Isolated.Start(Path.Combine(folder, "FastOcr.exe"), name, kind, 2L << 30, folder);
        // Keep room for one more full pipe read so extra bytes cannot be discarded at the output limit.
        return await program.Exchange(input, Ready.Length + 64 * 1024, Patience);
    }

    // With no pictures, the only answer must be the ready message. Closing the input also tests a clean exit.
    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task ReadyThenEof(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr.Ready." + kind;
        try
        {
            var clock = Stopwatch.StartNew();
            using var program = Isolated.Start(Path.Combine(folder, "FastOcr.exe"), name, kind, 2L << 30, folder);
            // Keep room for one more full pipe read so extra bytes cannot be discarded at the output limit.
            var outcome = await program.Exchange(ReadOnlyMemory<byte>.Empty, Ready.Length + 64 * 1024, Patience);
            var code = outcome.Code is uint value ? $"0x{value:X8}" : "unavailable";
            log.WriteLine($"{kind}: exit {code} after {clock.ElapsedMilliseconds} ms, {outcome.Output.Length} bytes");
            Assert.Equal(0u, outcome.Code);
            Assert.True(outcome.Output.AsSpan().SequenceEqual(Ready), "Expected just the version 1 ready message.");
        }
        finally { Isolated.Forget(name); }
    }

    /// <summary>The ready message is all that comes, so its length is the least that the caller can allow.</summary>
    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task Output_beyond_the_most_allowed_is_not_success(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr.Most." + kind;
        async Task<Outcome> UpTo(int most)
        {
            using var program = Isolated.Start(Path.Combine(folder, "FastOcr.exe"), name, kind, 2L << 30, folder);
            return await program.Exchange(ReadOnlyMemory<byte>.Empty, most, Patience);
        }
        try
        {
            var enough = await UpTo(Ready.Length);
            Assert.Equal(0u, enough.Code);
            Assert.Equal(Ready, enough.Output);
            var cut = await UpTo(Ready.Length - 1);
            Assert.Null(cut.Code);
            Assert.True(cut.Output.Length < Ready.Length, $"{cut.Output.Length} bytes");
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

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task A_picture_that_breaks_the_rules_ends_with_2(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr.Broken." + kind;
        // OcrFormat makes no head for a size that it does not allow.
        static byte[] Head(uint width, uint height) => [.. BitConverter.GetBytes(width), .. BitConverter.GetBytes(height)];
        // With all its pixels, so that a reader which took the size would answer, and not end for want of input.
        static byte[] Whole(uint width, uint height) => [.. Head(width, height), .. new byte[4 * width * height]];
        (string Why, byte[] Input)[] wrong =
        [
            ("part of a head", [1, 0, 0]), ("part of the pixels", [.. Head(2, 2), .. new byte[15]]), ("no width", Head(0, 1)),
            ("no height", Head(1, 0)), ("too wide", Whole(10_001, 1)), ("too high", Whole(1, 10_001)),
        ];
        try
        {
            foreach (var (why, input) in wrong)
            {
                var outcome = await Run(folder, name, kind, input);
                Assert.True(outcome.Code == 2, $"{why}: exit {outcome.Code:X}");
                // No answer comes for that picture.
                Assert.Equal(Ready, outcome.Output);
            }
            // Too many pixels to send them: the input stays open, and the reader has to end without waiting for them.
            using var program = Isolated.Start(Path.Combine(folder, "FastOcr.exe"), name, kind, 2L << 30, folder);
            var said = await program.Talk((input, output) =>
            {
                input.Write(Head(10_000, 10_000));
                var all = new MemoryStream();
                output.CopyTo(all);
                return all.ToArray();
            }, Patience);
            Assert.Equal(Ready, said);
            // It has ended, so this only asks how.
            Assert.Equal(2u, (await program.Exchange(ReadOnlyMemory<byte>.Empty, 0, Patience)).Code);
        }
        finally { Isolated.Forget(name); }
    }

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task A_missing_network_ends_with_3(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr.Missing." + kind;
        var copy = Path.Combine(AppContext.BaseDirectory, "without-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(copy, Path.GetRelativePath(folder, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
            // The whole copy starts, so what fails below is not that the container cannot read it.
            Assert.Equal(0u, (await Run(copy, name, kind, [])).Code);
            // Each network in turn, with the other one there.
            foreach (var one in new[] { "det", "rec" })
            {
                var network = Path.Combine(copy, $"PP-OCRv6_{one}_small.onnx");
                Assert.True(File.Exists(network));
                File.Move(network, network + ".away");
                var outcome = await Run(copy, name, kind, []);
                Assert.True(outcome.Code == 3, $"{one}: exit {outcome.Code:X}");
                Assert.Empty(outcome.Output);
                File.Move(network + ".away", network);
            }
        }
        finally
        {
            // What goes wrong while cleaning up is only noted, so that it does not hide what failed above.
            try { Isolated.Forget(name); }
            catch (Exception e) { log.WriteLine($"The container stays: {e.Message}"); }
            // A file of a program that has just ended may still be held.
            for (var attempt = 0; attempt < 5 && Directory.Exists(copy); attempt++)
            {
                try { Directory.Delete(copy, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.WriteLine($"The copy stays for now: {e.Message}");
                    await Task.Delay(500, CancellationToken.None);
                }
            }
        }
    }

    /// <summary>The length in front of an answer may be as long as the caller says, and not one byte longer.</summary>
    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task An_answer_longer_than_allowed_is_not_taken(ContainerKind kind)
    {
        var folder = Folder();
        var name = "Fast.Test.Ocr.Longest." + kind;
        ReadOnlyMemory<byte>[] blank = [OcrFormat.Head(60, 80), Enumerable.Repeat((byte)255, 4 * 60 * 80).ToArray()];
        async Task<byte[]?> Answer(int most)
        {
            using var program = Isolated.Start(Path.Combine(folder, "FastOcr.exe"), name, kind, 2L << 30, folder);
            Assert.NotNull(await program.Ask([], OcrFormat.LongestAnswer, Patience));
            return await program.Ask(blank, most, Patience);
        }
        try
        {
            var length = Assert.IsType<byte[]>(await Answer(OcrFormat.LongestAnswer)).Length;
            Assert.Equal(length, Assert.IsType<byte[]>(await Answer(length)).Length);
            Assert.Null(await Answer(length - 1));
        }
        finally { Isolated.Forget(name); }
    }
}
