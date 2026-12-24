namespace Fast.Read;

/// <summary>Why a document is not read (block 11).</summary>
public enum Refusal : byte { Damaged = 1, Locked = 2, Unknown = 3, TooLarge = 4 }

internal sealed class RefusedException(Refusal reason) : Exception
{
    public Refusal Reason => reason;

    public static RefusedException Damaged => new(Refusal.Damaged);
}

/// <summary>A limit that makes the answer incomplete (section 5). What has been written stays.</summary>
[Flags]
internal enum Reached : uint { None = 0, SharedTexts = 1, Answer = 2, Blocks = 4, Text = 8, Cells = 16 }

internal sealed class ReachedException(Reached limit) : Exception
{
    public Reached Limit => limit;
}

/// <summary>Section 5. All sizes in bytes.</summary>
internal sealed record Limits(long Part, long AllParts, long SharedTexts, long Answer, int Blocks, int Cells)
{
    public const int Document = 200_000_000, Entries = 10_000, Depth = 256, TextLength = 1_000_000;

    public static readonly Limits ToShow = new(200_000_000, 500_000_000, 100_000_000, 100_000_000, 3_000_000, 2_000_000);
    public static readonly Limits OnlyCells = new(2_000_000_000, 2_000_000_000, 200_000_000, 2_000_000_000, 20_000_000, 100_000_000);
}
