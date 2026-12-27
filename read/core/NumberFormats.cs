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

    public static string Show(string value, string format, bool from1904)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return "";
        var (date, time, percent, decimals) = Kind(format);
        if (percent) return Math.Abs(number) < 1e12 ? (number * 100).ToString("F" + Math.Min(decimals, 15), CultureInfo.InvariantCulture) + "%" : "";
        if (!date && !time) return "";
        // Excel counts a 29 February 1900 that never was, so days before March 1900 are one off.
        if (date && !from1904 && number < 1) return "";
        if (from1904) number += 1462;
        else if (number < 60) number += 1;
        else if (number < 61) return "";
        if (number is < 1 or >= 2_958_466) return "";
        var moment = new DateTime(1899, 12, 30).AddSeconds(Math.Round(number * 86_400));
        return moment.ToString(date ? time ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd" : "HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>Looks at the first part of a format, without what stands in quotes, in brackets or after a backslash.</summary>
    private static (bool Date, bool Time, bool Percent, int Decimals) Kind(string format)
    {
        var (date, time, percent, decimals, afterPoint) = (false, false, false, 0, false);
        for (var i = 0; i < format.Length && format[i] != ';'; i++)
        {
            switch (format[i])
            {
                case '\\' or '_' or '*': i++; break;
                case '"': i = Next('"', i); break;
                case '[':
                    // Hours that go on past 24 are not a time of day.
                    if (i + 1 < format.Length && format[i + 1] is ('h' or 'H' or 'm' or 'M' or 's' or 'S')) return default;
                    i = Next(']', i);
                    break;
                // An exponent, not the year that a lone e stands for.
                case 'e' or 'E' when i + 1 < format.Length && format[i + 1] is '+' or '-': return default;
                case 'y' or 'Y' or 'd' or 'D' or 'e' when !afterPoint: date = true; break;
                case 'h' or 'H' or 's' or 'S': time = true; break;
                case 'E': return default;
                case '%': percent = true; break;
                case '.': afterPoint = true; break;
                case '0' when afterPoint: decimals++; break;
                case 'G' or 'g': return default;
            }
        }
        return (date, time, percent, decimals);

        int Next(char end, int from)
        {
            var at = format.IndexOf(end, from + 1);
            return at < 0 ? format.Length : at;
        }
    }
}
