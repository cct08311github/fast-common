using System.Globalization;

namespace Fast.Read;

/// <summary>
/// Shows dates and percentages the simple way. Everything else stays as it is stored: a wrong picture of a number is
/// worse than a plain one.
/// </summary>
internal static class NumberFormats
{
    /// <summary>The formats that have a number instead of a text in the file. Some depend on the language of Excel; those are named by their number.</summary>
    public static string BuiltIn(int id) => id switch
    {
        0 => "General", 1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00", 9 => "0%", 10 => "0.00%", 11 => "0.00E+00", 12 => "# ?/?", 13 => "# ??/??",
        14 => "yyyy/m/d", 15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy", 18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "yyyy/m/d h:mm",
        37 => "#,##0 ;(#,##0)", 38 => "#,##0 ;[Red](#,##0)", 39 => "#,##0.00;(#,##0.00)", 40 => "#,##0.00;[Red](#,##0.00)", 45 => "mm:ss", 46 => "[h]:mm:ss", 47 => "mmss.0", 48 => "##0.0E+0", 49 => "@",
        _ => $"[{id}]",
    };

    private const int LongestFormat = 255;

    public static string Show(string value, string format, bool from1904)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return "";
        // Excel takes no longer one. A longer one is not known, and looking through it for each cell would take very long.
        if (format.Length > LongestFormat || Section(format, number) is not { } section) return "";
        var (date, time, percent) = Kind(section);
        if (percent) return Percent(number, section);
        if (!date && !time) return "";
        // Rounded first: what is checked must be what is shown, also just below a limit.
        const double day = 86_400;
        var seconds = Math.Round(number * day);
        // Before the day that the system starts with.
        if (seconds < 0) return "";
        // Excel counts a 29 February 1900 that never was, so days before March 1900 are one off.
        if (date && !from1904 && seconds < day) return "";
        if (from1904) seconds += 1462 * day;
        else if (seconds < 60 * day) seconds += day;
        else if (seconds < 61 * day) return "";
        if (seconds < day || seconds >= 2_958_466 * day) return "";
        var moment = new DateTime(1899, 12, 30).AddSeconds(seconds);
        return moment.ToString(date ? time ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd" : "HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The part of a format that is for this number: the first, and for zero the third when there is one. Null when this
    /// cannot be shown: a condition decides which part it is, or a negative number has a part of its own.
    /// </summary>
    private static string? Section(string format, double number)
    {
        var sections = new List<string>(4);
        var from = 0;
        for (var i = 0; i < format.Length; i++)
        {
            switch (format[i])
            {
                case '\\' or '_' or '*': i++; break;
                case '"': i = Next(format, '"', i); break;
                case '[':
                    if (i + 1 < format.Length && format[i + 1] is '<' or '>' or '=') return null;
                    i = Next(format, ']', i);
                    break;
                case ';':
                    sections.Add(format[from..i]);
                    from = i + 1;
                    break;
            }
        }
        sections.Add(format[Math.Min(from, format.Length)..]);
        if (number < 0 && sections.Count > 1) return null;
        return sections[number == 0 && sections.Count > 2 ? 2 : 0];
    }

    private static int Next(string format, char end, int from)
    {
        var at = format.IndexOf(end, from + 1);
        return at < 0 ? format.Length : at;
    }

    /// <summary>
    /// Only <c>0%</c> and <c>0.00%</c> with any number of zeros, colors aside: everything else would have to be built as
    /// Excel does it.
    /// </summary>
    private static string Percent(double number, string first)
    {
        for (var open = first.IndexOf('['); open >= 0; open = first.IndexOf('['))
        {
            var close = first.IndexOf(']', open);
            if (close < 0 || !IsColor(first.AsSpan(open + 1, close - open - 1))) return "";
            first = first.Remove(open, close - open + 1);
        }
        var plain = first == "0%" || first.Length > 3 && first.StartsWith("0.", StringComparison.Ordinal) && first[^1] == '%' && !first.AsSpan(2, first.Length - 3).ContainsAnyExcept('0');
        var decimals = Math.Max(first.Length - 3, 0);
        if (!plain || decimals > 15 || Math.Abs(number) >= 1e12) return "";
        // As a decimal of 15 digits, as Excel counts: 0.285 is half way between 28% and 29% and goes up. Zero has no sign.
        var percent = Math.Round((decimal)number * 100, decimals, MidpointRounding.AwayFromZero);
        return (percent == 0 ? 0m : percent).ToString("F" + decimals, CultureInfo.InvariantCulture) + "%";
    }

    private static bool IsColor(ReadOnlySpan<char> name)
    {
        foreach (var color in (ReadOnlySpan<string>)["Black", "Blue", "Cyan", "Green", "Magenta", "Red", "White", "Yellow"])
            if (name.Equals(color, StringComparison.OrdinalIgnoreCase)) return true;
        return name.StartsWith("Color", StringComparison.OrdinalIgnoreCase) && int.TryParse(name[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 56;
    }

    /// <summary>Looks at one part of a format, without what stands in quotes, in brackets or after a backslash.</summary>
    private static (bool Date, bool Time, bool Percent) Kind(string format)
    {
        var (date, time, percent, afterPoint) = (false, false, false, false);
        for (var i = 0; i < format.Length; i++)
        {
            switch (format[i])
            {
                case '\\' or '_' or '*': i++; break;
                case '"': i = Next(format, '"', i); break;
                case '[':
                    // Hours that go on past 24 are not a time of day.
                    var close = Next(format, ']', i);
                    if (IsElapsed(format.AsSpan(i + 1, close - i - 1))) return default;
                    i = close;
                    break;
                // An exponent, not the year that a lone e stands for.
                case 'e' or 'E' when i + 1 < format.Length && format[i + 1] is '+' or '-': return default;
                // Dates are also written with points; a lone e after one is taken for no year.
                case 'y' or 'Y' or 'd' or 'D': date = true; break;
                case 'e' when !afterPoint: date = true; break;
                case 'h' or 'H' or 's' or 'S': time = true; break;
                case 'E': return default;
                case '%': percent = true; break;
                case '.': afterPoint = true; break;
                case 'G' or 'g': return default;
            }
        }
        return (date, time, percent);

        // [h], [mm] and the like; a color such as [Magenta] starts with such a letter too.
        static bool IsElapsed(ReadOnlySpan<char> inside)
        {
            if (inside.IsEmpty || char.ToLowerInvariant(inside[0]) is not ('h' or 'm' or 's')) return false;
            foreach (var c in inside)
                if (char.ToLowerInvariant(c) != char.ToLowerInvariant(inside[0])) return false;
            return true;
        }
    }
}
