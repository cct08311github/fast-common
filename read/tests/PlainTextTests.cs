using Xunit;
using System.Text;

namespace Fast.Read.Tests;

public sealed class PlainTextTests
{
    /// <summary>Not registered here: that the reader does so is part of what is tested.</summary>
    private static Encoding Page(int page) => CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.GetEncoding(page);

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
        var encoding = Page(page);
        var lines = Of([.. encoding.GetPreamble(), .. encoding.GetBytes(text + "\r\n二")]);
        Assert.Equal([$"document Text {number} 1", "Body 0", $"p0.0.2 {text}", "p0.0.0 二"], lines[1..^1]);
    }

    [Theory]
    [InlineData(950, 4, Traditional)]
    [InlineData(54936, 5, Simplified)]
    [InlineData(1200, 2, "plain letters\tonly")]
    public void Guessed(int page, int number, string text)
    {
        var bytes = Page(page).GetBytes(text);
        Assert.Equal([$"document Text {number} 2", "Body 0", $"p0.0.0 {text}"], Of(bytes)[1..^1]);
        Assert.Equal([$"document Text {number} 0", "Body 0", $"p0.0.0 {text}"], Of(bytes, (byte)number)[1..^1]);
    }

    [Fact]
    public void An_asked_encoding_is_used_also_against_a_byte_order_mark()
    {
        byte[] file = [0xEF, 0xBB, 0xBF, (byte)'a'];
        Assert.Equal(["document Text 1 1", "Body 0", "p0.0.0 a"], Of(file, 1)[1..^1]);
        Assert.Equal(["document Text 5 0", "Body 0"], Of(file, 5)[1..3]);
        Assert.NotEqual("p0.0.0 a", Of(file, 5)[3]);
        Assert.Equal(["document Text 2 0", "Body 0"], Of(file, 2)[1..3]);
    }

    [Fact]
    public void Unreadable_bytes_are_shown()
    {
        Assert.Equal("p0.0.1 a<Unreadable:FFFE>好<Unreadable:E5A5>", Of([(byte)'a', 0xFF, 0xFE, .. "好"u8, 0xE5, 0xA5, (byte)'\n'], 1)[3]);
        // Half a character of UTF-16 at the end, and half a pair.
        Assert.Equal("p0.0.0 a<Unreadable:62>", Of([(byte)'a', 0, (byte)'b'], 2)[3]);
        Assert.Equal("p0.0.0 <Unreadable:00D8>a", Of([0, 0xD8, (byte)'a', 0], 2)[3]);
    }

    private const int Start = 1 << 20;

    /// <summary>Short lines of plain letters, the last one ended, so that what follows stands on a line of its own.</summary>
    private static byte[] Plain(int length) => [.. Enumerable.Range(1, length).Select(i => i % 100 == 0 || i == length ? (byte)'\n' : (byte)'a')];

    private static List<string> After(int plain, params byte[] rest) => Of([.. Plain(plain), .. rest]);

    [Theory]
    [InlineData(950, 4, Traditional)]
    [InlineData(54936, 5, Simplified)]
    public void What_is_no_UTF_8_far_behind_the_start_is_seen(int page, int number, string text)
    {
        var lines = After(Start + 10, Page(page).GetBytes(text));
        Assert.Equal($"document Text {number} 2", lines[1]);
        Assert.Equal($"p0.0.0 {text}", lines[^2]);
    }

    /// <summary>A character may stand across any boundary that the file is looked at in.</summary>
    [Theory]
    [InlineData(Start - 1)]
    [InlineData(Start)]
    [InlineData(Start + 1)]
    [InlineData(2 * Start - 1)]
    public void UTF_8_stays_UTF_8_with_a_character_across_a_boundary(int plain)
    {
        var lines = After(plain, "好"u8.ToArray());
        Assert.Equal(["document Text 1 0", "p0.0.0 好", "end 1 None"], [lines[1], lines[^2], lines[^1]]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(Start + 10)]
    public void A_character_cut_at_the_end_does_not_change_the_encoding(int plain)
    {
        var lines = After(plain, [.. "會議紀錄"u8, 0xE5, 0xA5]);
        Assert.Equal(["document Text 1 2", "p0.0.0 會議紀錄<Unreadable:E5A5>"], [lines[1], lines[^2]]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(Start + 10)]
    public void A_broken_byte_in_the_middle_does_not_change_the_encoding(int plain)
    {
        var lines = After(plain, [.. "會議"u8, 0xFF, .. "紀錄\n"u8, .. Plain(plain)]);
        Assert.Equal("document Text 1 2", lines[1]);
        Assert.Contains("p0.0.1 會議<Unreadable:FF>紀錄", lines);
    }

    /// <summary>One broken place in a hundred characters beyond plain letters, and one in any case.</summary>
    [Theory]
    [InlineData(2, 1, false)]
    [InlineData(3, 1, true)]
    [InlineData(199, 2, false)]
    [InlineData(200, 2, true)]
    [InlineData(200, 3, false)]
    public void Only_few_broken_places_leave_it_UTF_8(int characters, int broken, bool utf8)
    {
        var file = Encoding.UTF8.GetBytes(new string('好', characters)).Concat(Enumerable.Range(0, broken).SelectMany(_ => (byte[])[(byte)' ', 0xFF])).ToArray();
        Assert.Equal(utf8, Of(file)[1].StartsWith("document Text 1 "));
    }

    [Theory]
    [InlineData(950, 4, Traditional)]
    [InlineData(950, 4, "中華民國台北市信義區松仁路，聯絡人王小明，電話分機一二三。請於下週五前回覆，謝謝您的配合與協助。")]
    [InlineData(950, 4, "品名,數量,金額\n筆記型電腦,3,90000\n螢幕,5,25000\n合計,8,115000\n")]
    [InlineData(950, 4, "name,amount,note\nalpha,100,ok\nbeta,200,王\ngamma,300,ok\n")]
    [InlineData(950, 4, "A long line of plain letters with only very little of anything else: 台北.")]
    [InlineData(950, 4, "version 2 (測試版)")]
    [InlineData(54936, 5, Simplified)]
    [InlineData(54936, 5, "姓名,部门\n张伟,财务\n王芳,信息科技\n")]
    public void Big5_and_GB18030_are_not_taken_for_UTF_8(int page, int number, string text)
    {
        var bytes = Page(page).GetBytes(text);
        foreach (var file in (byte[][])[bytes, [.. Plain(Start + 10), .. bytes]]) Assert.Equal($"document Text {number} 2", Of(file)[1]);
    }

    [Fact]
    public void A_text_is_not_cut_within_a_surrogate_pair()
    {
        var plain = new string('a', Limits.TextLength - 1);
        var lines = Of(Encoding.UTF8.GetBytes(plain + "😀z"));
        Assert.Equal(["p0.0.0 " + plain, "end 0 Text"], lines[^2..]);
    }

    /// <summary>The broken byte far behind is not reached, so such a line takes no more memory than a text may.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Nothing_more_of_a_line_is_read_once_a_text_is_full(byte encoding)
    {
        byte[] file = [.. Enumerable.Repeat((byte)'a', 5 * Limits.TextLength), 0xFF, (byte)'\n', (byte)'b'];
        var lines = Of(file, encoding);
        Assert.Equal(["p0.0.1 " + new string('a', Limits.TextLength), "p0.0.0 b", "end 0 Text"], lines[^3..]);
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
