using Xunit;
using System.Buffers.Binary;
using System.IO.Compression;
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
        Assert.Equal("Damaged", Read(Make.Zip(("a", "1"), ("a", "2"))));
        Assert.Equal("Damaged", Read([.. "PK\x03\x04"u8]));
    }

    /// <summary>One entry whose directory and own header agree, so that only unpacking it can tell.</summary>
    private static byte[] Claiming(int field, Func<uint, uint> change)
    {
        var file = Make.Zip(("a.txt", new string('a', 1000)));
        foreach (var at in (int[])[14 + field, Directory(file) + 16 + field])
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), change(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at))));
        return file;
    }

    [Fact]
    public void Content_that_is_not_what_is_claimed_is_refused()
    {
        const int crc = 0, size = 8;
        Assert.Equal("a.txt:1000", Read(Claiming(crc, c => c)));
        Assert.Equal("Damaged", Read(Claiming(crc, c => c ^ 1)));
        Assert.Equal("Damaged", Read(Claiming(size, s => s + 1)));
        Assert.Equal("Damaged", Read(Claiming(size, s => s - 1)));
    }

    /// <summary>What unpacks to more than claimed is stopped at once, not at its end.</summary>
    [Fact]
    public void More_than_claimed_is_not_handed_out()
    {
        var file = Claiming(8, _ => 10);
        using var part = new Package(file, Limits.ToShow).Open("a.txt");
        var handed = 0;
        Assert.Throws<RefusedException>(() =>
        {
            var buffer = new byte[100];
            for (int count; (count = part.Read(buffer)) > 0;) handed += count;
        });
        Assert.Equal(0, handed);
    }

    private static byte[] Deflated(byte[] content, CompressionLevel level = CompressionLevel.Optimal)
    {
        var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, level, leaveOpen: true)) deflate.Write(content);
        return packed.ToArray();
    }

    /// <summary>A whole deflate stream stands where the entry says its data is: nothing may follow it there.</summary>
    [Fact]
    public void Bytes_behind_the_packed_data_are_refused()
    {
        var random = new Random(1);
        // Around the sizes of the buffers that deflate reads with.
        foreach (var length in (int[])[0, 1, 3, 100, 8190, 8192, 8200, 16_384, 40_000, 200_000])
        {
            var content = new byte[length];
            random.NextBytes(content);
            foreach (var level in (CompressionLevel[])[CompressionLevel.Optimal, CompressionLevel.NoCompression])
            {
                var packed = Deflated(content, level);
                string With(byte[] data) => Read(Zip([data], far: true, claimed: (ulong)data.Length, plain: content));
                Assert.Equal($"a:{length}", With(packed));
                foreach (var more in (int[])[1, 2, 10_000]) Assert.Equal("Damaged", With([.. packed, .. new byte[more]]));
            }
        }
        // Streams of each size in small steps, so that one ends at every place of a buffer.
        for (var length = 8150; length < 8230; length++)
        {
            var content = new byte[length];
            random.NextBytes(content);
            var packed = Deflated(content);
            Assert.Equal($"a:{length}", Read(Zip([packed], far: true, claimed: (ulong)packed.Length, plain: content)));
            Assert.Equal("Damaged", Read(Zip([[.. packed, 0]], far: true, claimed: (ulong)packed.Length + 1, plain: content)));
        }
    }

    /// <summary>A folder is not listed among the parts, but what it holds all the same is checked.</summary>
    [Fact]
    public void A_folder_with_content_is_refused()
    {
        var file = Make.Zip(("d/", ""), ("a", "1"));
        Assert.Equal("a:1", Read(file));
        // Deflate data with content, which the entry and the directory both claim to be of size 0.
        var packed = Deflated([1, 2, 3]);
        Assert.Equal("Damaged", Read(Folder(packed)));
        Assert.Equal("", Read(Folder(Deflated([]))));
        Assert.Equal("", Read(Folder([3, 0])));

        static byte[] Folder(byte[] data)
        {
            byte[] head = [20, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(data.Length), 0, 0, 0, 0, 2, 0, 0, 0];
            byte[] local = [.. "PK\x03\x04"u8, .. head, .. "d/"u8, .. data];
            byte[] list = [.. "PK\x01\x02"u8, 20, 0, .. head, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. "d/"u8];
            return [.. local, .. list, .. "PK\x05\x06"u8, 0, 0, 0, 0, 1, 0, 1, 0, .. BitConverter.GetBytes(list.Length), .. BitConverter.GetBytes(local.Length), 0, 0];
        }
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
        Assert.Equal(2, new Package(file, Limits.ToShow with { Part = 2000, AllParts = 4000 }).Parts().Count());
        Assert.Equal(Refusal.TooLarge, Assert.Throws<RefusedException>(() => new Package(file, Limits.ToShow with { Part = 1999 })).Reason);
        Assert.Equal(Refusal.TooLarge, Assert.Throws<RefusedException>(() => new Package(file, Limits.ToShow with { AllParts = 3999 }).Parts().Count()).Reason);
    }

    /// <summary>What both the entry and the directory say. A claim about the packed size only makes sense with deflate.</summary>
    /// <param name="plain">What deflate makes of the content, when it is deflate.</param>
    private static byte[] Head(byte[] content, bool far, bool sizesAfter, ulong? claimed, bool open, int extra, byte[]? plain = null)
    {
        plain ??= content;
        uint Sized(ulong size) => open ? 0 : far ? uint.MaxValue : (uint)size;
        return
        [
            45, 0, (byte)(sizesAfter ? 8 : 0), 0, (byte)(claimed is null ? 0 : 8), 0, 0, 0, 0, 0, .. BitConverter.GetBytes(open ? 0 : ~Crc32.Go(uint.MaxValue, plain)),
            .. BitConverter.GetBytes(Sized(claimed ?? (ulong)content.Length)), .. BitConverter.GetBytes(Sized((ulong)plain.Length)), 1, 0, (byte)extra, 0,
        ];
    }

    /// <summary>Entries a, b and so on, made by hand: with sizes of eight bytes, or with a record after the data.</summary>
    private static byte[] Zip(byte[][] contents, bool far = false, bool sizesAfter = false, ulong? claimed = null, (byte[] Content, int Start)? another = null, byte[]? plain = null, bool signed = true)
    {
        var (file, list) = (new MemoryStream(), new MemoryStream());
        foreach (var (i, content) in contents.Index())
        {
            var start = (int)file.Length;
            var whole = plain ?? content;
            byte[] sizes = [.. BitConverter.GetBytes((ulong)whole.Length), .. BitConverter.GetBytes(claimed ?? (ulong)content.Length)], extra = far ? [1, 0, 16, 0, .. sizes] : [];
            file.Write([.. "PK\x03\x04"u8, .. Head(content, far, sizesAfter, claimed, sizesAfter, sizesAfter ? 0 : extra.Length, plain), (byte)('a' + i), .. sizesAfter ? [] : extra, .. content]);
            if (sizesAfter) file.Write([.. signed ? "PK\x07\x08"u8 : default, .. BitConverter.GetBytes(~Crc32.Go(uint.MaxValue, whole)), .. far ? [.. sizes[8..], .. sizes[..8]] : (byte[])[.. sizes[8..12], .. sizes[..4]]]);
            List(content, i, start, extra);
        }
        if (another is { } more) List(more.Content, contents.Length, more.Start, []);
        var (at, count) = ((uint)file.Length, (byte)(contents.Length + (another is null ? 0 : 1)));
        file.Write(list.ToArray());
        file.Write([.. "PK\x05\x06"u8, 0, 0, 0, 0, count, 0, count, 0, .. BitConverter.GetBytes((uint)list.Length), .. BitConverter.GetBytes(at), 0, 0]);
        return file.ToArray();

        void List(byte[] content, int name, int start, byte[] extra) =>
            list.Write([.. "PK\x01\x02"u8, 45, 0, .. Head(content, far, sizesAfter, claimed, false, extra.Length, plain), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(start), (byte)('a' + name), .. extra]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Other_ways_to_write_it(bool far, bool sizesAfter)
    {
        Assert.Equal("a:3 b:2", Read(Zip(["abc"u8.ToArray(), "de"u8.ToArray()], far, sizesAfter)));
        // The record after the data may come without its sign.
        if (sizesAfter) Assert.Equal("a:3 b:2", Read(Zip(["abc"u8.ToArray(), "de"u8.ToArray()], far, sizesAfter, signed: false)));
        if (!far) return;
        var deflated = new MemoryStream();
        using (var deflate = new DeflateStream(deflated, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write("abc"u8);
        var packed = deflated.ToArray();
        string Claiming(ulong size) => Read(Zip([packed], far, sizesAfter, size, plain: "abc"u8.ToArray()));
        // With the true size it is read, so the claim is what is refused.
        Assert.Equal("a:3", Claiming((ulong)packed.Length));
        foreach (var size in (ulong[])[long.MaxValue, long.MaxValue - 10, 1UL << 62, ulong.MaxValue]) Assert.Equal("Damaged", Claiming(size));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_record_after_the_data_that_is_wrong_is_refused(bool far)
    {
        var width = far ? 8 : 4;
        // The CRC, the packed size and the size, behind the sign.
        foreach (var field in (int[])[4, 8, 8 + width])
        {
            var file = Zip(["abc"u8.ToArray()], far, sizesAfter: true);
            file[Find(file, "PK\u0007\u0008") + field] ^= 1;
            Assert.Equal("Damaged", Read(file));
        }
    }

    /// <summary>One stored entry "a" with "abc", with an end record of ZIP64 before the old one.</summary>
    /// <param name="old">The fields of the old record: two disk numbers, two numbers of entries, size and start.</param>
    private static byte[] Far(Func<uint[], uint[]> old, bool record = true)
    {
        var file = Zip(["abc"u8.ToArray()]);
        var end = End(file);
        var (size, start) = (BitConverter.ToUInt32(file, end + 12), BitConverter.ToUInt32(file, end + 16));
        var fields = old([0, 0, 1, 1, size, start]);
        byte[] far =
        [
            .. "PK\x06\x06"u8, .. BitConverter.GetBytes(44L), 45, 0, 45, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(1L), .. BitConverter.GetBytes(1L),
            .. BitConverter.GetBytes((long)size), .. BitConverter.GetBytes((long)start), .. "PK\x06\x07"u8, 0, 0, 0, 0, .. BitConverter.GetBytes((long)end), 1, 0, 0, 0,
        ];
        return
        [
            .. file[..end], .. record ? far : [], .. "PK\x05\x06"u8, .. fields.Take(4).SelectMany(f => BitConverter.GetBytes((ushort)f)),
            .. BitConverter.GetBytes(fields[4]), .. BitConverter.GetBytes(fields[5]), 0, 0,
        ];
    }

    [Fact]
    public void Old_fields_beside_a_far_record_must_agree_with_it()
    {
        Assert.Equal("a:3", Read(Far(f => f)));
        Assert.Equal("a:3", Read(Far(_ => [0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF, uint.MaxValue, uint.MaxValue])));
        for (var i = 0; i < 6; i++)
        {
            var field = i;
            Assert.Equal("a:3", Read(Far(f => { f[field] = field < 4 ? 0xFFFF : uint.MaxValue; return f; })));
            Assert.Equal("Damaged", Read(Far(f => { f[field]++; return f; })));
        }
    }

    [Fact]
    public void A_far_record_of_another_length_or_place_is_refused()
    {
        var file = Far(f => f);
        var far = Find(file, "PK\u0006\u0006");
        foreach (var length in (long[])[0, 43, 45, -1])
        {
            var claiming = (byte[])file.Clone();
            BitConverter.GetBytes(length).CopyTo(claiming, far + 4);
            Assert.Equal("Damaged", Read(claiming));
        }
        // With more data, and with something between it and its locator: a second record could stand there.
        byte[] longer = [.. file[..(far + 56)], .. new byte[4], .. file[(far + 56)..]];
        Assert.Equal("Damaged", Read(longer));
        longer[far + 4] = 48;
        Assert.Equal("Damaged", Read(longer));
    }

    /// <summary>.NET writes a record of ZIP64 for so many entries; it gets as far as their number.</summary>
    [Fact]
    public void A_far_record_of_NET_is_read()
    {
        var file = Make.Zip([.. Enumerable.Range(0, 70_000).Select(i => ($"{i}", ""))]);
        Assert.True(file.AsSpan().IndexOf("PK\u0006\u0006"u8) >= 0);
        Assert.Equal("TooLarge", Read(file));
    }

    [Fact]
    public void A_mark_without_a_far_record_is_refused()
    {
        Assert.Equal("a:3", Read(Far(f => f, record: false)));
        Assert.Equal("Damaged", Read(Far(f => [0xFFFF, 0xFFFF, .. f[2..]], record: false)));
        Assert.Equal("TooLarge", Read(Far(f => [0, 0, 0xFFFF, 0xFFFF, .. f[4..]], record: false)));
        Assert.Equal("Damaged", Read(Far(f => [.. f[..4], uint.MaxValue, f[5]], record: false)));
        Assert.Equal("Damaged", Read(Far(f => [.. f[..5], uint.MaxValue], record: false)));
    }

    [Theory]
    // In the far end record: the numbers of entries, the size and the start of the directory; in the locator: its place.
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(40)]
    [InlineData(48)]
    [InlineData(56 + 8)]
    public void Values_of_a_far_record_that_cannot_be_are_refused(int field)
    {
        foreach (var value in (ulong[])[ulong.MaxValue, long.MaxValue, 1UL << 63, 1UL << 32])
        {
            // The old fields leave all to the far record.
            var file = Far(_ => [0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF, uint.MaxValue, uint.MaxValue]);
            var far = Find(file, "PK\u0006\u0006");
            BitConverter.GetBytes(value).CopyTo(file, far + field);
            // Both numbers of entries must agree to be looked at further.
            if (field is 24 or 32) BitConverter.GetBytes(value).CopyTo(file, far + 56 - field);
            Assert.Contains(Read(file), (string[])["Damaged", "TooLarge"]);
        }
    }

    [Fact]
    public void A_negative_number_of_entries_is_refused()
    {
        // An empty directory, whose size and start fit, and 2^64 - 1 entries in it.
        byte[] far =
        [
            .. "PK\x06\x06"u8, .. BitConverter.GetBytes(44L), 45, 0, 45, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(-1L), .. BitConverter.GetBytes(-1L),
            .. new byte[16], .. "PK\x06\x07"u8, 0, 0, 0, 0, .. BitConverter.GetBytes(0L), 1, 0, 0, 0,
        ];
        byte[] end = [.. "PK\x05\x06"u8, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0];
        Assert.Equal("Damaged", Read([.. far, .. end]));
    }

    [Fact]
    public void Far_values_that_cannot_be_are_refused()
    {
        const uint mark = uint.MaxValue;
        foreach (var value in (long[])[-1, long.MinValue, long.MaxValue, 1L << 32])
        {
            Assert.Equal("Damaged", Extra(mark, 3, [3, value]));
            // A size that large is over the limit of a part before it is looked at as a size.
            Assert.Equal(value < 0 ? "Damaged" : "TooLarge", Extra(3, mark, [value, 3]));
        }
    }

    /// <summary>One stored entry with this extra field in the directory, and these sizes outside of it.</summary>
    private static string Extra(uint packed, uint size, params long[][] fields)
    {
        byte[] content = "abc"u8.ToArray(), extra = [.. fields.SelectMany(f => (byte[])[1, 0, (byte)(8 * f.Length), 0, .. f.SelectMany(BitConverter.GetBytes)])];
        var file = Zip([content]);
        var at = Directory(file);
        BitConverter.GetBytes(packed).CopyTo(file, at + 20);
        BitConverter.GetBytes(size).CopyTo(file, at + 24);
        file[at + 30] = (byte)extra.Length;
        var end = End(file);
        BitConverter.GetBytes(BitConverter.ToUInt32(file, end + 12) + (uint)extra.Length).CopyTo(file, end + 12);
        return Read([.. file[..end], .. extra, .. file[end..]]);
    }

    [Fact]
    public void Far_values_of_an_entry_must_agree_with_the_others()
    {
        const uint mark = uint.MaxValue;
        Assert.Equal("a:3", Extra(mark, mark, [3, 3]));
        Assert.Equal("a:3", Extra(3, mark, [3]));
        // More than the marked ones, all saying the same.
        Assert.Equal("a:3", Extra(3, 3, [3, 3]));
        Assert.Equal("a:3", Extra(3, mark, [3, 3, 0]));
        Assert.Equal("Damaged", Extra(3, 3, [2, 3]));
        Assert.Equal("Damaged", Extra(3, 3, [3, 2]));
        Assert.Equal("Damaged", Extra(mark, 3, [2, 3]));
        Assert.Equal("Damaged", Extra(3, 3, [3, 3, 1]));
        Assert.Equal("Damaged", Extra(mark, mark, [3, 3], [3, 3]));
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
