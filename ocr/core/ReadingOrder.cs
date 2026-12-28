
namespace Fast.Ocr;

/// <summary>Puts lines in the order in which a person reads them: rows from the top, and columns of running text one after the other.</summary>
internal static class ReadingOrder
{
    private const int LeastColumnLines = 4, MostColumns = 4;

    /// <summary>
    /// A page has no more than three gutters, and they are where few lines cross. Without a limit, lines that begin and end
    /// everywhere would make the search grow with every column.
    /// </summary>
    private const int PlacesToTry = 8;

    /// <summary>A line of running text is at least this many times as long as it is high. A cell of a table mostly is not.</summary>
    private const double LeastRunningLength = 7;

    /// <summary>A line with its place on the page after turning the page upright.</summary>
    private readonly record struct Item(ReadLine Line, double Left, double Top, double Right, double Bottom)
    {
        public double Height => Bottom - Top;
    }

    public static IReadOnlyList<ReadLine> Sort(IReadOnlyList<ReadLine> lines, int turns)
    {
        var items = lines.Select(l =>
        {
            var (sin, cos) = Math.SinCos(l.Angle);
            var (x, y) = (l.X + (l.Width * cos - l.Height * sin) / 2, l.Y + (l.Width * sin + l.Height * cos) / 2);
            (x, y) = turns switch { 1 => (y, -x), 2 => (-x, -y), 3 => (-y, x), _ => (x, y) };
            return new Item(l, x - l.Width / 2, y - l.Height / 2, x + l.Width / 2, y + l.Height / 2);
        }).OrderBy(i => i.Top).ToList();
        var result = new List<ReadLine>();
        if (items.Count > 0) Add([.. items], FindColumns([.. items], MostColumns, []), result);
        return result;
    }

    /// <summary>A white strip from top to bottom, and what parts the lines on both sides of it further. Null is one column.</summary>
    private sealed record Gutter(double At, Gutter? Before, Gutter? After)
    {
        public int Columns => (Before?.Columns ?? 1) + (After?.Columns ?? 1);
    }

    private static void Add(List<Item> items, Gutter? gutter, List<ReadLine> result)
    {
        if (gutter is null)
        {
            AddRows(items, result);
            return;
        }
        // Lines across a gutter part what is on both sides of it into bands, and nothing else.
        var band = new List<Item>();
        foreach (var item in items)
        {
            if (item.Left < gutter.At && item.Right > gutter.At)
            {
                AddBand();
                result.Add(item.Line);
            }
            else band.Add(item);
        }
        AddBand();

        void AddBand()
        {
            Add(band.Where(i => i.Right <= gutter.At).ToList(), gutter.Before, result);
            Add(band.Where(i => i.Right > gutter.At).ToList(), gutter.After, result);
            band.Clear();
        }
    }

    /// <summary>
    /// The gutters between at most so many columns of running text, or null when the lines are no such columns. The strip
    /// that the fewest lines cross comes first, so that a heading over two columns does not part the others.
    /// </summary>
    /// <param name="found">
    /// What is known already. The lines are always all those between two places, so these places and the number say which.
    /// </param>
    private static Gutter? FindColumns(Item[] items, int most, Dictionary<(double, double, int), Gutter?> found)
    {
        if (most < 2 || items.Length < 2 * LeastColumnLines) return null;
        var starts = items.Select(i => i.Left).Order().ToArray();
        var ends = items.Select(i => i.Right).Order().ToArray();
        var (left, right) = (starts[0], ends[^1]);
        if (found.TryGetValue((left, right, most), out var known)) return known;
        var places = new List<(int Across, double At)>();
        var (before, after, last) = (0, 0, (-1, -1));
        for (var percent = 20; percent <= 80; percent++)
        {
            var at = left + (right - left) * percent / 100;
            while (before < ends.Length && ends[before] <= at) before++;
            while (after < starts.Length && starts[after] < at) after++;
            // Places with the same lines on both sides are the same choice.
            if (last == (before, after)) continue;
            last = (before, after);
            var across = after - before;
            if (across <= items.Length * 0.2 && before >= LeastColumnLines && items.Length - after >= LeastColumnLines) places.Add((across, at));
        }
        Gutter? gutter = null;
        foreach (var (_, at) in places.OrderBy(p => p.Across).Take(PlacesToTry))
        {
            var first = items.Where(i => i.Right <= at).ToArray();
            var inFirst = FindColumns(first, most - 1, found);
            if (inFirst is null && !IsColumn(first)) continue;
            var rest = items.Where(i => i.Left >= at).ToArray();
            var inRest = FindColumns(rest, most - (inFirst?.Columns ?? 1), found);
            if (inRest is null && !IsColumn(rest)) continue;
            gutter = new(at, inFirst, inRest);
            break;
        }
        return found[(left, right, most)] = gutter;
    }

    /// <summary>Most lines of a column of running text are long and fill its width.</summary>
    private static bool IsColumn(Item[] lines)
    {
        if (lines.Length < LeastColumnLines) return false;
        var width = lines.Max(i => i.Right) - lines.Min(i => i.Left);
        return lines.Count(l => l.Right - l.Left > width * 0.7 && l.Right - l.Left >= l.Height * LeastRunningLength) >= lines.Length * 0.6;
    }

    private static void AddRows(List<Item> items, List<ReadLine> result)
    {
        var row = new List<Item>();
        foreach (var item in items.OrderBy(i => (i.Top + i.Bottom) / 2))
        {
            // Compared with the first of the row, so that slightly tilted rows do not run into each other.
            if (row.Count > 0 && (item.Top + item.Bottom) / 2 - (row[0].Top + row[0].Bottom) / 2 > Math.Min(item.Height, row[0].Height) * 0.45) Finish();
            row.Add(item);
        }
        Finish();

        void Finish()
        {
            result.AddRange(row.OrderBy(i => i.Left).Select(i => i.Line));
            row.Clear();
        }
    }
}
