namespace Fast.Ocr;

/// <summary>A character of a line that was read from a picture. Start and end are measured along the line.</summary>
public readonly record struct ReadCharacter(string Text, double Start, double End);

/// <summary>
/// A line of text that was read from a picture. X and Y are the corner where the line starts, on the side of the tops
/// of its characters. Angle is its direction, clockwise, in radians.
/// </summary>
public sealed record ReadLine(double X, double Y, double Width, double Height, double Angle, IReadOnlyList<ReadCharacter> Characters, double Sure)
{
    public string Text => string.Concat(Characters.Select(c => c.Text));

    public ReadLine Scale(double by) => new(X * by, Y * by, Width * by, Height * by, Angle, [.. Characters.Select(c => new ReadCharacter(c.Text, c.Start * by, c.End * by))], Sure);
}
