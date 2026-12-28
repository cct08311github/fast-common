using Fast.Sandbox;

namespace Fast.Probe;

// What the results mean, apart from the window, so that it can be tested.

internal enum Mark { Waiting, Good, Unclear, Bad }

/// <summary>What one kind of container did on this computer.</summary>
/// <param name="Unclear">Attempts that showed nothing: without an answer or with an unexpected error inside, or not possible outside either.</param>
/// <param name="Milliseconds">Until the program in the container was ready.</param>
internal sealed record IsolationResult(ContainerKind Kind, string? Failure, IReadOnlyList<string> NotRefused, IReadOnlyList<string> Unclear, double Milliseconds)
{
    /// <summary>It ran, and nothing worked that this kind has to refuse. Whether every attempt showed that is in Unclear.</summary>
    public bool RefusedAll => Failure is null && NotRefused.All(name => Open && name == Attempts.ReadSettings);

    /// <summary>It ran, and every attempt was refused that this kind has to refuse.</summary>
    public bool Holds => RefusedAll && Unclear.Count == 0;

    /// <summary>Windows lets ordinary containers read the user's settings, but not change them.</summary>
    public bool Open => Kind == ContainerKind.Ordinary && NotRefused.Contains(Attempts.ReadSettings);

    /// <summary>Something got out: the program did what it must not. One that did not start or end has shown no such thing.</summary>
    public bool Breached => Failure == Findings.Escaped || Failure is null && !RefusedAll;
}

internal static class Findings
{
    public const string Escaped = "有網路連線從隔離區出來";

    /// <summary>A kind that was breached is bad, however well the other one did.</summary>
    public static Mark Overall(IReadOnlyList<IsolationResult> results) =>
        results.Any(r => r.Breached) ? Mark.Bad : results.All(r => r.Holds) ? Mark.Good : results.Any(r => r.RefusedAll) ? Mark.Unclear : Mark.Bad;

    public static string NotStarted(StartStep step, int code)
    {
        // What the launcher says on a drive that keeps no rules about who may read, such as FAT32 or exFAT.
        const int notSupported = 50;
        var move = step == StartStep.Folder && code == notSupported ? "。請移到 NTFS 磁碟" : "";
        return $"無法啟動：步驟 {(int)step}（{step}），代碼 {code}{move}";
    }
}
