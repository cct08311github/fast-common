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
}
