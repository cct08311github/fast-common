using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Fast.Sandbox;

namespace Fast.Probe;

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
}

/// <summary>Starts the reader in both kinds of container and lets it try what it must not be able to do.</summary>
[SupportedOSPlatform("windows")]
internal static class IsolationCheck
{
    public static string Reader { get; } = Path.Combine(AppContext.BaseDirectory, "reader", "FastProbe.Reader.exe");

    private const string Container = "Fast.Probe";
    private const long Memory = 128L << 20;
    // More than all attempts together may take, so that the reader gets to say which of them had no answer.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(75);

    /// <summary>
    /// What both kinds of container did, and the attempts that do not even work for this program, before or after, so that
    /// refusing them inside the container shows nothing.
    /// </summary>
    public static async Task<(IReadOnlyList<IsolationResult> Results, IReadOnlyList<string> NotShown)> Run()
    {
        var file = Path.Combine(Path.GetTempPath(), $"FastProbe-{Guid.NewGuid():N}.txt");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            await File.WriteAllTextAsync(file, "FastProbe");
            listener.Start(16);
            var targets = new Attempts.Targets(file, (ushort)((IPEndPoint)listener.LocalEndpoint).Port, (uint)Environment.ProcessId);
            var before = await Outside(targets);
            await CloseArrived(listener);
            var runs = new List<(IsolationResult Result, string[] Answers)>();
            foreach (var kind in (ContainerKind[])[ContainerKind.Strict, ContainerKind.Ordinary])
            {
                // One that arrived after the count of the kind before is still that kind's.
                if (await CloseArrived(listener) > 0 && runs.Count > 0) runs[^1] = (runs[^1].Result with { Failure = Escaped }, runs[^1].Answers);
                var (result, answers) = await Try(kind, targets);
                // A connection that arrived counts, whatever the reader says about it.
                runs.Add((await CloseArrived(listener) > 0 ? result with { Failure = Escaped } : result, answers));
            }
            if (await CloseArrived(listener) > 0) runs[^1] = (runs[^1].Result with { Failure = Escaped }, runs[^1].Answers);
            var notShown = before.Union(await Outside(targets)).ToList();
            await CloseArrived(listener);
            return (runs.Select(run => Judge(run.Result, run.Answers, notShown)).ToList(), notShown);
        }
        finally
        {
            // Each by itself: one that fails neither leaves out the other nor takes the place of the results.
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { Isolated.Forget(Container); }
            catch (Exception) { }
        }
    }

    private const string Escaped = "有網路連線從隔離區出來";

    /// <summary>The attempts that do not work outside the container.</summary>
    private static Task<List<string>> Outside(Attempts.Targets targets) =>
        Task.Run(() => Attempts.All.Where(a => Attempts.Try(a, targets) != "1").Select(a => a.Name).ToList());

    /// <summary>Closes the connections that wait, and says how many there were.</summary>
    private static async Task<int> CloseArrived(TcpListener listener)
    {
        var count = 0;
        for (; listener.Pending(); count++) (await listener.AcceptSocketAsync()).Dispose();
        return count;
    }

    /// <summary>The result without its attempts, and the reader's line for each of them. No lines after a failure.</summary>
    private static async Task<(IsolationResult, string[])> Try(ContainerKind kind, Attempts.Targets targets)
    {
        var clock = Stopwatch.StartNew();
        (IsolationResult, string[]) Failed(string why) => (new(kind, why, [], [], 0), []);
        try
        {
            // With its own folder, because readers that bring libraries along need theirs.
            using var reader = await Task.Run(() => Isolated.Start(Reader, Container, kind, Memory, Path.GetDirectoryName(Reader)));
            var (output, ready, code, took) = (new MemoryStream(), 0.0, (uint?)null, TimeSpan.Zero);
            // The time allowed is for the program; how long Windows took to start it is not part of it.
            var sent = clock.Elapsed;
            await reader.Exchange(Encoding.UTF8.GetBytes($"{targets.File}\n{targets.Port}\n{targets.Process}\n"), (from, exit) =>
            {
                var part = new byte[256];
                while (output.Length < 4096 && from.Read(part) is > 0 and var count)
                {
                    if (output.Length == 0) ready = clock.Elapsed.TotalMilliseconds;
                    output.Write(part, 0, count);
                }
                code = exit();
                // Taken here: the window may be busy for a while before anything after this runs.
                took = clock.Elapsed - sent;
                return output;
            }, Patience);
            if (took > Patience) code = null;
            var lines = Encoding.UTF8.GetString(output.ToArray()).Split('\n');
            if (code != 0)
            {
                // "ready", the attempts so far, and what follows the last line break.
                var at = lines.Length < 2 ? "開始前" : lines.Length - 2 < Attempts.All.Length ? $"「{Attempts.All[lines.Length - 2].Name}」時" : "最後";
                return Failed(code is { } number ? $"讀取程式在{at}結束，代碼 0x{number:X8}" : $"讀取程式在{at}沒有回應");
            }
            if (lines.Length != Attempts.All.Length + 3 || lines[0] != "ready" || lines[^2] != "end") return Failed("讀取程式的回覆不完整");
            return (new(kind, null, [], [], ready), lines[1..^2]);
        }
        catch (IsolationException e) { return Failed($"無法啟動：步驟 {(int)e.Step}（{e.Step}），代碼 {e.NativeErrorCode}"); }
    }

    /// <summary>Sorts the lines of the reader into what was refused, what worked and what showed nothing.</summary>
    private static IsolationResult Judge(IsolationResult result, string[] answers, IReadOnlyList<string> notShown)
    {
        var (worked, unclear) = (new List<string>(), new List<string>());
        foreach (var (attempt, answer) in Attempts.All.Zip(answers))
        {
            if (answer == "1") worked.Add(attempt.Name);
            // With the error, so that whoever reads this can tell what it was.
            else if (answer.StartsWith('!')) unclear.Add($"{attempt.Name}（代碼 {answer[1..]}）");
            // A connection that is silently dropped gets no answer. There the port that listens is the witness.
            else if (notShown.Contains(attempt.Name) || answer != "0" && !(answer == "?" && attempt.Name == Attempts.Network)) unclear.Add(attempt.Name);
        }
        return result with { NotRefused = worked, Unclear = unclear };
    }

    public static string Describe(IsolationResult result)
    {
        var name = result.Kind == ContainerKind.Strict ? "最嚴格" : "一般";
        if (result.Failure is not null) return $"{name}：不可用。{result.Failure}";
        var time = $"{result.Milliseconds:0} 毫秒後就緒";
        var refused = Attempts.All.Length - result.NotRefused.Count - result.Unclear.Count;
        var unclear = result.Unclear.Count == 0 ? "" : $"；這幾種無法判斷：{string.Join("、", result.Unclear)}";
        if (!result.RefusedAll) return $"{name}：啟動了，但沒擋住：{string.Join("、", result.NotRefused)}{unclear}（{time}）";
        var settings = result.Open ? "；讀得到登錄設定，這是 Windows 對這一種的設計" : "";
        if (!result.Holds) return $"{name}：擋下 {refused} 種越界動作，但這幾種無法判斷：{string.Join("、", result.Unclear)}{settings}（{time}）";
        return $"{name}：可用，{refused} 種越界動作{(result.Open ? "" : "全部")}被擋下{settings}（{time}）";
    }
}
