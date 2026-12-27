using Xunit;
using System.Text;

namespace Fast.Read.Tests;

public sealed class PlainTextTests
{
    static PlainTextTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private const string Traditional = "本次會議決議事項如下，請各單位於期限內完成。";
    private const string Simplified = "本次会议决议事项如下，请各单位于期限内完成。";

    private static List<string> Of(byte[] file, byte encoding = 0) => Blocks.Of(file, encoding: encoding);

    [Fact]
    public void Lines()
    {
        Assert.Equal(["ready 1", "document Text 1 2", "Body 0", "p0.0.1 a", "p0.0.2 b", "p0.0.3", "p0.0.0 c", "end 1 None"], Of("a\nb\r\n\rc"u8.ToArray()));
        Assert.Equal(["ready 1", "document Text 1 2", "Body 0", "end 1 None"], Of([]));
    }

    [Theory]
    [InlineData(65001, 1, Traditional)]
    [InlineData(1200, 2, Simplified)]
    [InlineData(1201, 3, Traditional)]
    public void Marked(int page, int number, string text)
    {
        var encoding = Encoding.GetEncoding(page);
        var lines = Of([.. encoding.GetPreamble(), .. encoding.GetBytes(text + "\r\n二")]);
        Assert.Equal([$"document Text {number} 1", "Body 0", $"p0.0.2 {text}", "p0.0.0 二"], lines[1..^1]);
    }

    [Theory]
    [InlineData(950, 4, Traditional)]
    [InlineData(54936, 5, Simplified)]
    [InlineData(1200, 2, "plain letters\tonly")]
    public void Guessed(int page, int number, string text)
    {
        var bytes = Encoding.GetEncoding(page).GetBytes(text);
        Assert.Equal([$"document Text {number} 2", "Body 0", $"p0.0.0 {text}"], Of(bytes)[1..^1]);
        Assert.Equal([$"document Text {number} 0", "Body 0", $"p0.0.0 {text}"], Of(bytes, (byte)number)[1..^1]);
    }

    [Fact]
    public void Unreadable_bytes_are_shown()
    {
        Assert.Equal("p0.0.1 a<Unreadable:FFFE>好<Unreadable:E5A5>", Of([(byte)'a', 0xFF, 0xFE, .. "好"u8, 0xE5, 0xA5, (byte)'\n'], 1)[3]);
        // Half a character of UTF-16 at the end, and half a pair.
        Assert.Equal("p0.0.0 a<Unreadable:62>", Of([(byte)'a', 0, (byte)'b'], 2)[3]);
        Assert.Equal("p0.0.0 <Unreadable:00D8>a", Of([0, 0xD8, (byte)'a', 0], 2)[3]);
    }

    [Fact]
    public void Not_a_text()
    {
        Assert.Contains("refused Unknown", Of([1, 0, 0, 2, 0, 9, 9, 9, 0, 0, 0, 7]));
        Assert.Contains("refused Locked", Of([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0]));
    }

    [Fact]
    public void Wrong_input_is_not_answered()
    {
        var good = Blocks.Input([1, 2, 3]);
        foreach (var bad in (byte[][])[good[..7], good[..^1], [.. good, 0], [2, .. good[1..]], [1, 3, .. good[2..]], [1, 1, 6, .. good[3..]], [1, 1, 0, 1, .. good[4..]]])
            Assert.False(Document.Read(new MemoryStream(bad), new MemoryStream()));
    }

    /// <summary>Millions of pieces are more than a block holds: that is seen while they are collected, not after.</summary>
    [Fact]
    public void Too_many_pieces_of_one_line()
    {
        var file = new byte[16 << 20];
        for (var i = 0; i < file.Length; i++) file[i] = i % 2 == 0 ? (byte)0x80 : (byte)'a';
        var before = GC.GetAllocatedBytesForCurrentThread();
        var lines = Of(file, 1);
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("end 0 Answer", lines[^1]);
        Assert.True(used < 1_500_000_000, $"{used}");
    }

    /// <summary>Only as much is written out as digits as the answer can keep.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_very_long_piece_that_is_no_text(byte encoding)
    {
        var file = new byte[40 << 20];
        file.AsSpan().Fill(0x81);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var lines = Of(file, encoding);
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("end 0 Text", lines[^1]);
        // Only of UTF-8: the other decoders allocate for every wrong byte, which would hide the digits.
        if (encoding == 1) Assert.True(used < 1_900_000_000, $"{used}");
    }

    [Fact]
    public void Long_texts_are_cut()
    {
        var lines = Of(Encoding.ASCII.GetBytes(new string('a', Limits.TextLength + 1)));
        Assert.Equal("end 0 Text", lines[^1]);
        Assert.Equal(Limits.TextLength + "p0.0.0 ".Length, lines[^2].Length);
    }
}
