using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Fast.Page;

/// <summary>
/// The fonts of Windows, chosen the way PDFium chooses them when it may ask Windows itself. For one thread at a time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsFonts : IPageFonts, IDisposable
{
    private const uint Collection = 0x66637474, Names = 0x656D616E, MostNames = 1 << 20, None = 0xFFFFFFFF;
    private const int MostName = 31, Bold = 700, TrueTypeOnly = 7, MostLength = 256 << 20;
    private const int SystemFont = 13;
    private const int DefaultCharset = 1, ShiftJis = 128, Hangul = 129, Gb2312 = 134, Big5 = 136;

    private readonly nint _screen = CreateCompatibleDC(0);
    private nint _font;
    private uint _table;

    public (int Length, int Start)? Find(WantedFont wanted)
    {
        Drop();
        var (name, weight, italic) = Standard(wanted.Name, wanted.Weight, wanted.Italic);
        if (!Choose(name, weight, italic, wanted.Charset, wanted.Pitch) || !IsNamed(name))
        {
            // Windows took another one. When the document says for which writing the font is, that is still better than none.
            Drop();
            if (wanted.Charset == DefaultCharset || !Choose(Substitute(name, wanted.Charset), weight, italic, wanted.Charset, wanted.Pitch)) return null;
        }
        var (whole, rest) = (GetFontData(_screen, Collection, 0, null, 0), GetFontData(_screen, 0, 0, null, 0));
        // Nothing for the fonts of old kinds, which PDFium cannot read.
        if (rest is None or 0) return null;
        _table = whole is None or 0 ? 0 : Collection;
        var length = _table == 0 ? rest : whole;
        return length > MostLength || rest > length ? null : ((int)length, (int)(length - rest));
    }

    public bool Read(int at, Span<byte> target)
    {
        fixed (byte* to = target) return _font != 0 && GetFontData(_screen, _table, (uint)at, to, (uint)target.Length) == target.Length;
    }

    public void Dispose()
    {
        Drop();
        _ = DeleteDC(_screen);
    }

    /// <summary>The fonts that every PDF program has to know, by the names that they have in Windows.</summary>
    private static (byte[] Name, int Weight, bool Italic) Standard(ReadOnlySpan<byte> name, int weight, bool italic)
    {
        var dash = name.IndexOf((byte)'-');
        var windows = (dash < 0 ? name : name[..dash]) switch
        {
            var family when family.SequenceEqual("Courier"u8) => "Courier New"u8,
            var family when family.SequenceEqual("Helvetica"u8) => "Arial"u8,
            var family when family.SequenceEqual("Times"u8) => "Times New Roman"u8,
            _ => default,
        };
        if (windows.IsEmpty) return (name.ToArray(), weight, italic);
        var style = dash < 0 ? default : name[dash..];
        return (windows.ToArray(), style.IndexOf("Bold"u8) > 0 ? Bold : weight, italic || style.IndexOf("Italic"u8) > 0 || style.IndexOf("Oblique"u8) > 0);
    }

    private static byte[] Substitute(byte[] name, int charset) => charset switch
    {
        ShiftJis => (name.AsSpan().IndexOf("Mincho"u8) >= 0 ? "MS PMincho"u8 : "MS PGothic"u8).ToArray(),
        Hangul => "Gulim"u8.ToArray(),
        Gb2312 => "SimSun"u8.ToArray(),
        Big5 => (name.AsSpan().IndexOf("MSung"u8) >= 0 ? "MingLiU"u8 : "PMingLiU"u8).ToArray(),
        _ => name,
    };

    private bool Choose(byte[] name, int weight, bool italic, int charset, int pitch)
    {
        // The name is given in the encoding of the system, as the document has it.
        Span<byte> ended = stackalloc byte[MostName + 1];
        ended.Clear();
        name.AsSpan(0, Math.Min(name.Length, MostName)).CopyTo(ended);
        fixed (byte* text = ended) _font = CreateFontA(-10, 0, 0, 0, weight, italic ? 1u : 0, 0, 0, (uint)charset, TrueTypeOnly, 0, 0, (uint)pitch, text);
        if (_font == 0) return false;
        _ = SelectObject(_screen, _font);
        return true;
    }

    /// <summary>
    /// Whether Windows chose the font that was asked for. It tells the name in the language of the system, so the names in the
    /// font itself count as well.
    /// </summary>
    private bool IsNamed(byte[] name)
    {
        Span<byte> chosen = stackalloc byte[100];
        int length;
        fixed (byte* text = chosen) length = GetTextFaceA(_screen, chosen.Length, text) - 1;
        if (length > 0 && (name.AsSpan().SequenceEqual(chosen[..length]) || Ascii.EqualsIgnoreCase(name, chosen[..length]))) return true;
        var size = GetFontData(_screen, Names, 0, null, 0);
        if (size is None or > MostNames) return false;
        var table = new byte[size];
        fixed (byte* to = table) if (GetFontData(_screen, Names, 0, to, size) != size) return false;
        return FontNames.Contains(table, name);
    }

    private void Drop()
    {
        if (_font == 0) return;
        _ = SelectObject(_screen, GetStockObject(SystemFont));
        _ = DeleteObject(_font);
        _font = 0;
    }

    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint like);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint screen);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint screen, nint thing);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint thing);
    [LibraryImport("gdi32")] private static partial nint GetStockObject(int which);
    [LibraryImport("gdi32")] private static partial int GetTextFaceA(nint screen, int room, byte* name);
    [LibraryImport("gdi32")] private static partial uint GetFontData(nint screen, uint table, uint at, byte* target, uint count);
    [LibraryImport("gdi32")]
    private static partial nint CreateFontA(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charset, uint precision, uint clipping, uint quality, uint pitch, byte* name);
}

/// <summary>The table "name" of a font.</summary>
internal static class FontNames
{
    private const int ForWindows = 3, Family = 1, FullName = 4;

    /// <summary>Whether this is a name of the font for Windows.</summary>
    internal static bool Contains(ReadOnlySpan<byte> table, ReadOnlySpan<byte> name)
    {
        if (table.Length < 6 || name.IsEmpty) return false;
        var (count, texts) = (BinaryPrimitives.ReadUInt16BigEndian(table[2..]), BinaryPrimitives.ReadUInt16BigEndian(table[4..]));
        for (var i = 0; i < count && 6 + (i + 1) * 12 <= table.Length; i++)
        {
            var entry = table.Slice(6 + i * 12, 12);
            var (platform, kind) = (BinaryPrimitives.ReadUInt16BigEndian(entry), BinaryPrimitives.ReadUInt16BigEndian(entry[6..]));
            int length = BinaryPrimitives.ReadUInt16BigEndian(entry[8..]), at = texts + BinaryPrimitives.ReadUInt16BigEndian(entry[10..]);
            if (platform != ForWindows || kind is not (Family or FullName) || length != name.Length * 2 || at + length > table.Length) continue;
            if (Ascii.EqualsIgnoreCase(name, Encoding.BigEndianUnicode.GetString(table.Slice(at, length)))) return true;
        }
        return false;
    }
}
