namespace Fast.Read;

internal sealed class RefusedException(Refusal reason) : Exception
{
    public Refusal Reason => reason;

    public static RefusedException Damaged => new(Refusal.Damaged);
}

/// <summary>A limit that makes the answer incomplete (section 5). What has been written stays.</summary>
internal sealed class ReachedException(Reached limit) : Exception
{
    public Reached Limit => limit;
}

/// <summary>Section 5. All sizes in bytes.</summary>
internal sealed record Limits(long Part, long AllParts, long SharedTexts, AnswerLimits Answer)
{
    public const int Document = 200_000_000, Entries = 10_000, Depth = 256, TextLength = 1_000_000;

    /// <summary>
    /// The most of one list that the reader has to keep, such as links or styles: a small file can name more than the
    /// memory holds. Shared texts have the limit of their bytes instead, to which each adds <see cref="SharedText"/>.
    /// </summary>
    public const int Kept = 1_000_000, SharedText = 16;

    public static readonly Limits ToShow = new(200_000_000, 500_000_000, 100_000_000, AnswerLimits.ToShow);
    public static readonly Limits OnlyCells = new(2_000_000_000, 2_000_000_000, 200_000_000, AnswerLimits.OnlyCells);

    /// <summary>Asked before one more is added to a list of which there are <paramref name="count"/>.</summary>
    public static void Keep(int count)
    {
        if (count >= Kept) throw new RefusedException(Refusal.TooLarge);
    }
}
