using Xunit;
using System.Buffers.Binary;
using System.Text;

namespace Fast.Read.Tests;

public sealed class PackageTests
{
    private static byte[] Good => Make.Zip(("a.txt", new string('a', 1000)), ("b.txt", "bbb"));

    private static string Read(byte[] file)
    {
        try
        {
            var package = new Package(file, Limits.ToShow);
            return string.Join(' ', package.Parts().Select(p => $"{p.Name}:{p.Size}"));
        }
        catch (RefusedException e) { return e.Reason.ToString(); }
    }

    private static byte[] Changed(Func<byte[], int> place, byte value)
    {
        var file = Good;
        file[place(file)] = value;
        return file;
    }

    private static int Find(byte[] file, string sign, int from = 0) => from + file.AsSpan(from).IndexOf(Encoding.Latin1.GetBytes(sign));
    private static int Directory(byte[] file) => Find(file, "PK\u0001\u0002");
    private static int End(byte[] file) => Find(file, "PK\u0005\u0006");

    [Fact]
    public void Reads() => Assert.Equal("a.txt:1000 b.txt:3", Read(Good));

    [Fact]
    public void Crc() => Assert.Equal(0xCBF43926u, ~Crc32.Go(uint.MaxValue, "123456789"u8));

    [Fact]
    public void Differences_are_refused()
    {
        Assert.Equal("Locked", Read(Changed(f => Directory(f) + 8, 1)));
        Assert.Equal("Damaged", Read(Changed(f => Directory(f) + 10, 12))); // another method
        Assert.Equal("Damaged", Read(Changed(f => Directory(f) + 16, 0xEE))); // CRC
        Assert.Equal("Damaged", Read(Changed(f => Directory(f) + 24, 0xEE))); // size
        Assert.Equal("Damaged", Read(Changed(f => Directory(f) + 46, (byte)'c'))); // name
        Assert.Equal("Damaged", Read(Changed(f => Directory(f) + 42, 7))); // place
        Assert.Equal("Damaged", Read(Changed(f => End(f) + 10, 1))); // number of entries
        Assert.Equal("Damaged", Read([.. Good, 0]));
        Assert.Equal("Damaged", Read(Good[..^1]));
        Assert.Equal("Damaged", Read(Make.Zip(("a", "1"), ("A", "2"))));
        Assert.Equal("Damaged", Read([.. "PK\x03\x04"u8]));
    }

    [Fact]
    public void Two_ends_are_refused()
    {
        // The remark of the first end is a second one.
        var file = Good;
        var end = file.AsSpan(End(file)).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(End(file) + 20), (ushort)end.Length);
        Assert.Equal("Damaged", Read([.. file, .. end]));
    }

    [Fact]
    public void Every_cut_and_many_changes_end_in_an_answer()
    {
        var file = Make.Word("<w:p><w:r><w:t>text</w:t></w:r></w:p>");
        for (var length = 0; length < file.Length; length++) Assert.StartsWith("end ", Blocks.Of(file[..length])[^1]);
        var random = new Random(1);
        for (var i = 0; i < 3000; i++)
        {
            var changed = (byte[])file.Clone();
            for (var n = random.Next(1, 4); n > 0; n--) changed[random.Next(changed.Length)] = (byte)random.Next(256);
            Assert.StartsWith("end ", Blocks.Of(changed)[^1]);
        }
    }

    [Fact]
    public void Too_much_is_refused()
    {
        var file = Make.Zip(("a", new string('a', 2000)), ("b", new string('b', 2000)));
        Assert.Throws<RefusedException>(() => new Package(file, Limits.ToShow with { Part = 1999 }));
        Assert.Throws<RefusedException>(() => new Package(file, Limits.ToShow with { AllParts = 3999 }).Parts().Count());
    }

    /// <summary>What both the entry and the directory say. A claim about the packed size only makes sense with deflate.</summary>
    private static byte[] Head(byte[] content, bool far, bool sizesAfter, ulong? claimed, bool open, int extra)
    {
        uint Sized(ulong size) => open ? 0 : far ? uint.MaxValue : (uint)size;
        return
        [
            45, 0, (byte)(sizesAfter ? 8 : 0), 0, (byte)(claimed is null ? 0 : 8), 0, 0, 0, 0, 0, .. BitConverter.GetBytes(open ? 0 : ~Crc32.Go(uint.MaxValue, content)),
            .. BitConverter.GetBytes(Sized(claimed ?? (ulong)content.Length)), .. BitConverter.GetBytes(Sized((ulong)content.Length)), 1, 0, (byte)extra, 0,
        ];
    }

    /// <summary>Entries a, b and so on, made by hand: with sizes of eight bytes, or with a record after the data.</summary>
    private static byte[] Zip(byte[][] contents, bool far = false, bool sizesAfter = false, ulong? claimed = null, (byte[] Content, int Start)? another = null)
    {
        var (file, list) = (new MemoryStream(), new MemoryStream());
        foreach (var (i, content) in contents.Index())
        {
            var start = (int)file.Length;
            byte[] sizes = [.. BitConverter.GetBytes((ulong)content.Length), .. BitConverter.GetBytes(claimed ?? (ulong)content.Length)], extra = far ? [1, 0, 16, 0, .. sizes] : [];
            file.Write([.. "PK\x03\x04"u8, .. Head(content, far, sizesAfter, claimed, sizesAfter, sizesAfter ? 0 : extra.Length), (byte)('a' + i), .. sizesAfter ? [] : extra, .. content]);
            if (sizesAfter) file.Write([.. "PK\x07\x08"u8, .. BitConverter.GetBytes(~Crc32.Go(uint.MaxValue, content)), .. far ? [.. sizes[8..], .. sizes[..8]] : (byte[])[.. sizes[8..12], .. sizes[..4]]]);
            List(content, i, start, extra);
        }
        if (another is { } more) List(more.Content, contents.Length, more.Start, []);
        var (at, count) = ((uint)file.Length, (byte)(contents.Length + (another is null ? 0 : 1)));
        file.Write(list.ToArray());
        file.Write([.. "PK\x05\x06"u8, 0, 0, 0, 0, count, 0, count, 0, .. BitConverter.GetBytes((uint)list.Length), .. BitConverter.GetBytes(at), 0, 0]);
        return file.ToArray();

        void List(byte[] content, int name, int start, byte[] extra) =>
            list.Write([.. "PK\x01\x02"u8, 45, 0, .. Head(content, far, sizesAfter, claimed, false, extra.Length), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(start), (byte)('a' + name), .. extra]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Other_ways_to_write_it(bool far, bool sizesAfter)
    {
        Assert.Equal("a:3 b:2", Read(Zip(["abc"u8.ToArray(), "de"u8.ToArray()], far, sizesAfter)));
        if (far) foreach (var size in (ulong[])[long.MaxValue, long.MaxValue - 10, 1UL << 62, ulong.MaxValue]) Assert.Equal("Damaged", Read(Zip(["abc"u8.ToArray()], far, sizesAfter, size)));
    }

    [Fact]
    public void Entries_in_one_another_are_refused()
    {
        var inner = "abc"u8.ToArray();
        byte[] entry = [.. "PK\x03\x04"u8, .. Head(inner, false, false, null, false, 0), (byte)'b', .. inner];
        Assert.Equal("a:34", Read(Zip([entry])));
        Assert.Equal("Damaged", Read(Zip([entry], another: (inner, 31))));
    }
}
