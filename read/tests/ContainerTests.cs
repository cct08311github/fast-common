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

    /// <summary>Also after a failure; nothing was made where the test is skipped.</summary>
    private static void Forget(string container)
    {
        if (Environment.GetEnvironmentVariable("FAST_READER") is not null) Isolated.Forget(container);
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
        try
        {
            foreach (var document in documents)
            {
                var clock = Stopwatch.StartNew();
                var outcome = await Ask(name, kind, Blocks.Input(document));
                log.WriteLine($"{kind}: {clock.ElapsedMilliseconds} ms");
                Assert.True(outcome.Ended, $"{outcome.Code:X} {System.Text.Encoding.UTF8.GetString(outcome.Output)}");
                Assert.Equal(Blocks.Of(document), Blocks.Lines(outcome.Output));
            }
            Assert.Equal(2u, (await Ask(name, kind, [9])).Code);
        }
        finally { Forget(name); }
    }

    /// <summary>Block by block, so that this side never has the whole answer.</summary>
    [Fact]
    public async Task A_large_workbook_is_read_while_it_arrives()
    {
        // Skips before the workbook is made.
        var program = Program();
        const int rows = 200_000, columns = 5;
        var sheet = new System.Text.StringBuilder("<sheetData>");
        for (var row = 1; row <= rows; row++)
        {
            sheet.Append("<row>");
            for (var column = 1; column <= columns; column++) sheet.Append($"<c><v>{row * column}.5</v></c>");
            sheet.Append("</row>");
        }
        var input = DocumentAnswer.Question(Make.Workbook(sheet.Append("</sheetData>").ToString()), Purpose.OnlyCells);
        const string name = "Fast.Test.Read.Large";
        try
        {
            using (var reader = Isolated.Start(program, name, ContainerKind.Strict, 256 << 20))
            {
                var clock = Stopwatch.StartNew();
                var (first, cells) = (TimeSpan.Zero, 0L);
                var end = await reader.Exchange(input, (output, code) =>
                {
                    Block? last = null;
                    foreach (var block in DocumentAnswer.Read(output, Purpose.OnlyCells, code))
                    {
                        if (last is null) first = clock.Elapsed;
                        if (block is SheetRowBlock row) cells += row.Cells.Count;
                        last = block;
                    }
                    return last;
                }, TimeSpan.FromSeconds(30));
                log.WriteLine($"{cells} cells: first block after {first.TotalMilliseconds:0} ms, all after {clock.ElapsedMilliseconds} ms");
                Assert.Equal((new EndBlock(true, Reached.None), (long)rows * columns), (end, cells));
            }
            // Too little time: the program is ended, and the result is null whatever was made of the output.
            using (var reader = Isolated.Start(program, name, ContainerKind.Strict, 256 << 20))
                Assert.Null(await reader.Exchange(input, (output, code) => DocumentAnswer.Read(output, Purpose.OnlyCells, code).Last(), TimeSpan.FromMilliseconds(100)));
        }
        finally { Forget(name); }
    }

    [Fact]
    public async Task Much_goes_through()
    {
        // Skips before the text is made.
        _ = Program();
        try
        {
            var text = new byte[40 << 20];
            Array.Fill(text, (byte)'a');
            for (var i = 80; i < text.Length; i += 81) text[i] = (byte)'\n';
            var clock = Stopwatch.StartNew();
            var outcome = await Ask("Fast.Test.Read.Much", ContainerKind.Strict, Blocks.Input(text));
            log.WriteLine($"40 MB of lines: {clock.ElapsedMilliseconds} ms, {outcome.Output.Length} bytes");
            Assert.Equal(new EndBlock(true, Reached.None), DocumentAnswer.Read(outcome.Output, Purpose.Show, outcome.Code).Last());
        }
        finally { Forget("Fast.Test.Read.Much"); }
    }
}
