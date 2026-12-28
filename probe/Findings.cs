using Fast.Sandbox;

namespace Fast.Probe;

// What the results mean, apart from the window, so that it can be tested.

internal enum Mark { Waiting, Good, Unclear, Bad }

/// <summary>What one kind of container did on this computer.</summary>
/// <param name="Unclear">Attempts that showed nothing: without an answer or with an unexpected error inside, or not possible outside either.</param>
/// <param name="Milliseconds">Until the program in the container was ready.</param>
internal sealed record IsolationResult(ContainerKind Kind, string? Failure, IReadOnlyList<string> NotRefused, IReadOnlyList<string> Unclear, double Milliseconds)
{
    /// <summary>What worked that this kind has to refuse, also in a program that did not come to its end.</summary>
    public IEnumerable<string> LetThrough => NotRefused.Where(name => !(Open && name == Attempts.ReadSettings));

    /// <summary>It ran, and nothing worked that this kind has to refuse. Whether every attempt showed that is in Unclear.</summary>
    public bool RefusedAll => Failure is null && !LetThrough.Any();

    /// <summary>It ran, and every attempt was refused that this kind has to refuse.</summary>
    public bool Holds => RefusedAll && Unclear.Count == 0;

    /// <summary>Windows lets ordinary containers read the user's settings, but not change them.</summary>
    public bool Open => Kind == ContainerKind.Ordinary && NotRefused.Contains(Attempts.ReadSettings);

    /// <summary>Something got out: the program did what it must not. One that did not start or end has shown that only where an attempt says so.</summary>
    public bool Breached => Failure == Findings.Escaped || LetThrough.Any();
}

internal static class Findings
{
    public const string Escaped = "有網路連線從隔離區出來";

    /// <summary>A kind that was breached is bad, however well the other one did.</summary>
    public static Mark Overall(IReadOnlyList<IsolationResult> results) =>
        results.Any(r => r.Breached) ? Mark.Bad : results.All(r => r.Holds) ? Mark.Good : results.Any(r => r.RefusedAll) ? Mark.Unclear : Mark.Bad;

    /// <summary>
    /// The lines of the reader for its attempts, after the one that says it is ready. What follows the last line break is
    /// left out, as it may be cut short.
    /// </summary>
    public static string[] Answered(string[] lines) => lines.Length < 2 ? [] : lines[1..^1];

    /// <summary>Sorts the lines of the reader into what was refused, what worked and what showed nothing.</summary>
    public static IsolationResult Judge(IsolationResult result, IEnumerable<string> attempts, string[] answers, IReadOnlyList<string> notShown)
    {
        var (worked, unclear) = (new List<string>(), new List<string>());
        foreach (var (name, answer) in attempts.Zip(answers))
        {
            if (answer == "1") worked.Add(name);
            // With the error, so that whoever reads this can tell what it was.
            else if (answer.StartsWith('!')) unclear.Add($"{name}（代碼 {answer[1..]}）");
            // A connection that is silently dropped gets no answer. There the port that listens is the witness.
            else if (notShown.Contains(name) || answer != "0" && !(answer == "?" && name == Attempts.Network)) unclear.Add(name);
        }
        return result with { NotRefused = worked, Unclear = unclear };
    }

    public static string NotStarted(StartStep step, int code)
    {
        // What the launcher says on a drive that keeps no rules about who may read, such as FAT32 or exFAT.
        const int notSupported = 50;
        var move = step == StartStep.Folder && code == notSupported ? "。請移到 NTFS 磁碟" : "";
        return $"無法啟動：步驟 {(int)step}（{step}），代碼 {code}{move}";
    }
}
