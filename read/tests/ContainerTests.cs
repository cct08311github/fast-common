using System.Diagnostics;
using System.Runtime.Versioning;
using Fast.Sandbox;
using Xunit;

namespace Fast.Read.Tests;

/// <summary>
/// The real reader in both kinds of container. FAST_READER names the program; the launcher, fast_sandbox.dll, must be on
/// the path.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ContainerTests(ITestOutputHelper log)
{
    private const long Memory = 1L << 30;

    private static async Task<Outcome> Ask(string container, ContainerKind kind, byte[] input)
    {
        using var reader = Isolated.Start(Program(), container, kind, Memory);
        return await reader.Exchange(input, 128 << 20, TimeSpan.FromSeconds(20));
    }

    private static string Program()
    {
        var program = Environment.GetEnvironmentVariable("FAST_READER");
        Assert.SkipWhen(program is null, "Needs Windows and FAST_READER.");
        return Path.GetFullPath(program);
    }

    [Theory]
    [InlineData(ContainerKind.Strict)]
    [InlineData(ContainerKind.Ordinary)]
    public async Task Reads(ContainerKind kind)
    {
        var name = "Fast.Test.Read." + kind;
        // One of each kind of document, so that everything the program needs has been loaded.
        byte[][] documents = ["文字\n"u8.ToArray(), [0xA4, 0xE5, 0xA6, 0x72], Make.Word("<w:p><w:r><w:t>字</w:t></w:r></w:p>"), Make.Workbook("<sheetData><row><c><v>1</v></c></row></sheetData>")];
        foreach (var document in documents)
        {
            var clock = Stopwatch.StartNew();
            var outcome = await Ask(name, kind, Blocks.Input(document));
            log.WriteLine($"{kind}: {clock.ElapsedMilliseconds} ms");
            Assert.True(outcome.Ended, $"{outcome.Code:X} {System.Text.Encoding.UTF8.GetString(outcome.Output)}");
            Assert.Equal(Blocks.Of(document), Blocks.Lines(outcome.Output));
        }
        Assert.Equal(2u, (await Ask(name, kind, [9])).Code);
        Isolated.Forget(name);
    }

    [Fact]
    public async Task Much_goes_through()
    {
        var text = new byte[40 << 20];
        Array.Fill(text, (byte)'a');
        for (var i = 80; i < text.Length; i += 81) text[i] = (byte)'\n';
        var clock = Stopwatch.StartNew();
        var outcome = await Ask("Fast.Test.Read.Much", ContainerKind.Strict, Blocks.Input(text));
        log.WriteLine($"40 MB of lines: {clock.ElapsedMilliseconds} ms, {outcome.Output.Length} bytes");
        Assert.Equal(new EndBlock(true, Reached.None), DocumentAnswer.Read(outcome.Output, outcome.Code).Last());
        Isolated.Forget("Fast.Test.Read.Much");
    }
}
