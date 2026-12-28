namespace Fast.Protocol;

/// <summary>Which paths mean the same file for both programs (section 6).</summary>
public static class Paths
{
    private const int Longest = 32_000, LongestPart = 255;

    public static bool IsAccepted(string path)
    {
        if (path.Length > Longest || !IsUnicode(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = path[2..].Split('\\');
            return parts.Length >= 2 && parts.All(IsPart) && !parts[0].Contains('@')
                && parts[1].ToLowerInvariant() is not ("pipe" or "mailslot" or "ipc$");
        }
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        return path.Length == 3 || path[3..].Split('\\').All(IsPart);
    }

    /// <summary>Windows allows names with half a surrogate pair, which cannot be written as UTF-8.</summary>
    internal static bool IsUnicode(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (i + 1 == text.Length || !char.IsSurrogatePair(text[i], text[i + 1])) return false;
            i++;
        }
        return true;
    }

    private static bool IsPart(string part) =>
        part.Length is > 0 and <= LongestPart && part[^1] is not ('.' or ' ')
        && !part.Any(c => c < ' ' || "<>:\"/|?*".Contains(c)) && !IsDevice(part);

    private static bool IsDevice(string part)
    {
        var name = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
                && name[3] is (>= '0' and <= '9') or '¹' or '²' or '³');
    }
}
