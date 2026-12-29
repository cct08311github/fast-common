using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Fast.Read;

/// <summary>
/// A ZIP file in memory (section 4). The one that comes with .NET stops at the size an entry claims, does not check
/// the CRC and keeps equal names, so the directory is read here.
/// </summary>
internal sealed class Package
{
    private const int EndLength = 22, DirectoryLength = 46, LocalLength = 30, FarLength = 56;
    private const uint EndSign = 0x06054b50, DirectorySign = 0x02014b50, LocalSign = 0x04034b50, FarEndSign = 0x06064b50, FarPlaceSign = 0x07064b50, AfterSign = 0x08074b50;

    private readonly byte[] _file;
    private readonly Limits _limits;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private long _unpacked;

    private sealed record Entry(string Name, bool Packed, uint Crc, long PackedSize, long Size, long Place)
    {
        public bool Opened;
        public byte[]? Hash;
    }

    public Package(byte[] file, Limits limits)
    {
        (_file, _limits) = (file, limits);
        ReadDirectory();
    }

    public static bool HasSign(ReadOnlySpan<byte> file) => file.StartsWith("PK\x03\x04"u8) || file.StartsWith("PK\x05\x06"u8);

    /// <summary>In a fixed order, whatever the order in the file.</summary>
    public IEnumerable<string> Names => _entries.Values.Select(e => e.Name).Order(StringComparer.Ordinal);

    public bool Has(string name) => _entries.ContainsKey(name);

    /// <summary>The part as a stream that fails when the entry is not what it claims to be. It must be read to its end.</summary>
    public Stream Open(string name)
    {
        var entry = _entries[name];
        entry.Opened = true;
        return Unpack(entry);
    }

    /// <summary>Name, whether it has been read, size and SHA-256 of all parts.</summary>
    public IEnumerable<(string Name, bool Read, long Size, byte[] Hash)> Parts()
    {
        foreach (var entry in _entries.Values.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var folder = entry.Name.EndsWith('/') && entry.Size == 0;
            // A folder is not listed, but data that it has is checked like any other: it must unpack to nothing.
            if (entry.Hash is null && !(folder && entry.PackedSize == 0))
            {
                using var content = Unpack(entry);
                content.CopyTo(Stream.Null);
            }
            if (folder) continue;
            yield return (entry.Name, entry.Opened, entry.Size, entry.Hash!);
        }
    }

    private Stream Unpack(Entry entry)
    {
        // Counted each time: many links can lead to one part.
        _unpacked += entry.Size;
        if (_unpacked > _limits.AllParts) throw new RefusedException(Refusal.TooLarge);
        if (!entry.Packed) return new Checked(new MemoryStream(_file, (int)entry.Place, (int)entry.PackedSize, writable: false), null, entry);
        var bytes = new LastAlone(_file, (int)entry.Place, (int)entry.PackedSize);
        return new Checked(new DeflateStream(bytes, CompressionMode.Decompress), bytes, entry);
    }

    private void ReadDirectory()
    {
        var end = FindEnd();
        var record = At(end, EndLength);
        long count = Short(record, 10), size = Int(record, 12), start = Int(record, 16);
        long directoryEnd = end;
        if (end >= 20 && Int(At(end - 20, 20), 0) == FarPlaceSign)
        {
            directoryEnd = (long)Long(At(end - 20, 20), 8);
            var far = At(directoryEnd, FarLength);
            // Some programs look for the record right before its place instead of where that says, and take the length
            // it claims. Only a record without more data that stands there is read in one way.
            if (directoryEnd != end - 20 - FarLength || Long(far, 4) != FarLength - 12) throw RefusedException.Damaged;
            if (Int(far, 0) != FarEndSign || Int(far, 16) != Int(far, 20) || Long(far, 24) != Long(far, 32)) throw RefusedException.Damaged;
            // Some programs take the old fields: each must say the same or that it stands in the far record.
            if (!Agrees((ulong)Short(record, 4), ushort.MaxValue, Int(far, 16)) || !Agrees((ulong)Short(record, 6), ushort.MaxValue, Int(far, 20))
                || !Agrees((ulong)Short(record, 8), ushort.MaxValue, Long(far, 24)) || !Agrees((ulong)Short(record, 10), ushort.MaxValue, Long(far, 32))
                || !Agrees(Int(record, 12), uint.MaxValue, Long(far, 40)) || !Agrees(Int(record, 16), uint.MaxValue, Long(far, 48)))
                throw RefusedException.Damaged;
            (count, size, start) = ((long)Long(far, 32), (long)Long(far, 40), (long)Long(far, 48));
        }
        // Without one, a disk number that says it stands there is wrong; the other fields then fail the checks below.
        else if (Short(record, 4) != Short(record, 6) || Short(record, 8) != Short(record, 10) || Short(record, 4) == ushort.MaxValue)
            throw RefusedException.Damaged;
        if (count < 0) throw RefusedException.Damaged;
        if (count > Limits.Entries) throw new RefusedException(Refusal.TooLarge);
        if (start < 0 || size < 0 || start > directoryEnd || size != directoryEnd - start) throw RefusedException.Damaged;

        var at = start;
        var areas = new List<(long Start, long End)>();
        for (var i = 0; i < count; i++)
        {
            var head = At(at, DirectoryLength);
            if (Int(head, 0) != DirectorySign) throw RefusedException.Damaged;
            int nameLength = Short(head, 28), extraLength = Short(head, 30), remarkLength = Short(head, 32);
            var name = At(at + DirectoryLength, nameLength);
            var extra = At(at + DirectoryLength + nameLength, extraLength);
            var (entry, area) = ReadEntry(head, name, extra, start);
            if (!_entries.TryAdd(entry.Name, entry)) throw RefusedException.Damaged;
            areas.Add(area);
            at += DirectoryLength + nameLength + extraLength + remarkLength;
        }
        if (at != directoryEnd) throw RefusedException.Damaged;
        areas.Sort();
        for (var i = 1; i < areas.Count; i++)
            if (areas[i].Start < areas[i - 1].End) throw RefusedException.Damaged;
    }

    private static bool Agrees(ulong old, ulong mark, ulong far) => old == mark || old == far;

    /// <summary>The end record, whose remark must reach exactly to the end of the file. Two of them could be read in two ways.</summary>
    private long FindEnd()
    {
        long found = -1;
        var lowest = Math.Max(0, _file.Length - EndLength - ushort.MaxValue);
        for (var at = _file.Length - EndLength; at >= lowest; at--)
        {
            if (Int(At(at, 4), 0) != EndSign || at + EndLength + Short(At(at, EndLength), 20) != _file.Length) continue;
            if (found >= 0) throw RefusedException.Damaged;
            found = at;
        }
        return found >= 0 ? found : throw RefusedException.Damaged;
    }

    private (Entry Entry, (long Start, long End) Area) ReadEntry(ReadOnlySpan<byte> head, ReadOnlySpan<byte> name, ReadOnlySpan<byte> extra, long directory)
    {
        const int encrypted = 0x1 | 0x40 | 0x2000, sizesAfter = 0x8;
        int flags = Short(head, 8), method = Short(head, 10);
        var crc = Int(head, 16);
        long packed = Int(head, 20), size = Int(head, 24), start = Int(head, 42);
        ReadFar(extra, ref size, ref packed, ref start);
        if ((flags & encrypted) != 0) throw new RefusedException(Refusal.Locked);
        if (method is not (0 or 8) || packed < 0 || size < 0 || start < 0 || start > directory) throw RefusedException.Damaged;
        if (size > _limits.Part) throw new RefusedException(Refusal.TooLarge);

        var local = At(start, LocalLength);
        int localName = Short(local, 26), localExtra = Short(local, 28);
        if (Int(local, 0) != LocalSign || Short(local, 6) != flags || Short(local, 8) != method || !At(start + LocalLength, localName).SequenceEqual(name))
            throw RefusedException.Damaged;
        long hereSize = Int(local, 22), herePacked = Int(local, 18), unused = 0;
        ReadFar(At(start + LocalLength + localName, localExtra), ref hereSize, ref herePacked, ref unused);
        var place = start + LocalLength + localName + localExtra;
        if (packed > directory - place || (method == 0 && packed != size)) throw RefusedException.Damaged;
        var end = place + packed;
        if ((flags & sizesAfter) == 0)
        {
            if (Int(local, 14) != crc || hereSize != size || herePacked != packed) throw RefusedException.Damaged;
        }
        else
        {
            // The entry may leave its sizes open, but what it says must be right; the record after the data has them all.
            if ((Int(local, 14) != 0 && Int(local, 14) != crc) || (hereSize != 0 && hereSize != size) || (herePacked != 0 && herePacked != packed)) throw RefusedException.Damaged;
            end = AfterData(end, directory, crc, packed, size);
        }
        return (new(NameOf(name, flags), method == 8, crc, packed, size, place), (start, end));
    }

    /// <summary>The record after the data: with or without a sign, with sizes of four or eight bytes.</summary>
    private long AfterData(long at, long directory, uint crc, long packed, long size)
    {
        foreach (var sign in (ReadOnlySpan<int>)[4, 0])
        {
            foreach (var wide in (ReadOnlySpan<int>)[4, 8])
            {
                var length = sign + 4 + 2 * wide;
                if (at + length > directory) continue;
                var record = At(at, length);
                if (sign == 4 && Int(record, 0) != AfterSign) continue;
                long Size(ReadOnlySpan<byte> r, int place) => wide == 4 ? Int(r, place) : (long)Long(r, place);
                if (Int(record, sign) == crc && Size(record, sign + 4) == packed && Size(record, sign + 4 + wide) == size) return at + length;
            }
        }
        throw RefusedException.Damaged;
    }

    /// <summary>Sizes that do not fit into four bytes stand in an extra field.</summary>
    private static void ReadFar(ReadOnlySpan<byte> extra, ref long size, ref long packed, ref long start)
    {
        var found = false;
        ReadOnlySpan<byte> field = default;
        while (extra.Length >= 4)
        {
            int kind = Short(extra, 0), length = Short(extra, 2);
            if (length > extra.Length - 4) throw RefusedException.Damaged;
            if (kind == 1)
            {
                // Of two, programs could differ in which they take.
                if (found) throw RefusedException.Damaged;
                found = true;
                field = extra.Slice(4, length);
            }
            extra = extra[(4 + length)..];
        }
        if (!found) return;

        // The field has either the values that are marked alone, or all of them up to some point; the others must then
        // say what stands outside, because a program could take them instead. Four more bytes are the number of a disk.
        Span<long> values = [size, packed, start];
        var marked = values.Count(uint.MaxValue);
        var alone = field.Length == 8 * marked || field.Length == 8 * marked + 4;
        if (!alone && (field.Length > 28 || field.Length % 8 is not (0 or 4))) throw RefusedException.Damaged;
        var at = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var mark = values[i] == uint.MaxValue;
            if (alone ? !mark : at + 8 > field.Length)
            {
                if (!alone && mark) throw RefusedException.Damaged;
                continue;
            }
            var far = (long)Long(field, at);
            at += 8;
            if (!mark && far != values[i]) throw RefusedException.Damaged;
            values[i] = far;
        }
        (size, packed, start) = (values[0], values[1], values[2]);
    }

    private static string NameOf(ReadOnlySpan<byte> name, int flags)
    {
        const int utf8 = 0x800;
        // Names in documents are plain letters. Others are only shown, so the exact old encoding does not matter.
        try { return ((flags & utf8) != 0 ? new UTF8Encoding(false, true) : Encoding.Latin1).GetString(name).Replace('\\', '/').TrimStart('/'); }
        catch (DecoderFallbackException) { throw RefusedException.Damaged; }
    }

    private ReadOnlySpan<byte> At(long at, int length) =>
        at >= 0 && at <= _file.Length - length ? _file.AsSpan((int)at, length) : throw RefusedException.Damaged;

    private static int Short(ReadOnlySpan<byte> from, int at) => BinaryPrimitives.ReadUInt16LittleEndian(from[at..]);
    private static uint Int(ReadOnlySpan<byte> from, int at) => BinaryPrimitives.ReadUInt32LittleEndian(from[at..]);
    private static ulong Long(ReadOnlySpan<byte> from, int at) => BinaryPrimitives.ReadUInt64LittleEndian(from[at..]);

    /// <summary>
    /// Hands out the last byte only when asked again. Deflate asks for no more once its data has ended, so a last byte
    /// that was never asked for stands behind that end, and one more request after it says that the data has no end.
    /// </summary>
    private sealed class LastAlone(byte[] file, int place, int length) : MemoryStream(file, place, length, writable: false)
    {
        private bool _starved;

        /// <summary>Whether the data ends exactly with these bytes. Without any there is nothing that could hide.</summary>
        public bool EndsHere => Length == 0 || Position == Length && !_starved;

        public override int Read(byte[] buffer, int offset, int count)
        {
            _starved |= Position == Length;
            return base.Read(buffer, offset, (int)Math.Min(count, Math.Max(Length - Position - 1, 1)));
        }
    }

    /// <summary>Counts and checks what comes out, up to the natural end.</summary>
    private sealed class Checked(Stream inner, LastAlone? packed, Entry entry) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private uint _crc = uint.MaxValue;
        private long _count;

        public override int Read(Span<byte> place)
        {
            if (place.IsEmpty) return 0;
            int count;
            try { count = inner.Read(place); }
            catch (InvalidDataException) { throw RefusedException.Damaged; }
            _count += count;
            if (_count > entry.Size) throw RefusedException.Damaged;
            if (count > 0)
            {
                _crc = Crc32.Go(_crc, place[..count]);
                _hash.AppendData(place[..count]);
            }
            else if (entry.Hash is null)
            {
                if (_count != entry.Size || ~_crc != entry.Crc || packed is { EndsHere: false }) throw RefusedException.Damaged;
                entry.Hash = _hash.GetHashAndReset();
            }
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                _hash.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>The check of ZIP files, eight bytes at a time.</summary>
internal static class Crc32
{
    private static readonly uint[][] Tables = Make();

    public static uint Go(uint crc, ReadOnlySpan<byte> bytes)
    {
        var t = Tables;
        for (; bytes.Length >= 8; bytes = bytes[8..])
        {
            var low = crc ^ BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            var high = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
            crc = t[7][low & 0xFF] ^ t[6][(low >> 8) & 0xFF] ^ t[5][(low >> 16) & 0xFF] ^ t[4][low >> 24]
                ^ t[3][high & 0xFF] ^ t[2][(high >> 8) & 0xFF] ^ t[1][(high >> 16) & 0xFF] ^ t[0][high >> 24];
        }
        foreach (var b in bytes) crc = t[0][(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[][] Make()
    {
        var tables = new uint[8][];
        for (var i = 0; i < 8; i++) tables[i] = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB88320 : value >> 1;
            tables[0][i] = value;
        }
        for (var i = 1; i < 8; i++)
            for (var j = 0; j < 256; j++)
                tables[i][j] = tables[0][tables[i - 1][j] & 0xFF] ^ (tables[i - 1][j] >> 8);
        return tables;
    }
}
