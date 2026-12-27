using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Fast.Sandbox;

namespace Fast.Probe;

/// <summary>What one kind of container did on this computer.</summary>
/// <param name="Unclear">Attempts that showed nothing: without an answer inside, or not possible outside either.</param>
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
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Attempts that do not even work for this program, so that refusing them inside the container shows nothing.</summary>
    public static async Task<(IReadOnlyList<IsolationResult> Results, IReadOnlyList<string> NotShown)> Run()
    {
        var file = Path.Combine(Path.GetTempPath(), $"FastProbe-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "FastProbe");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(16);
        try
        {
            var targets = new Attempts.Targets(file, (ushort)((IPEndPoint)listener.LocalEndpoint).Port, (uint)Environment.ProcessId);
            var notShown = await Task.Run(() => Attempts.All.Where(a => Attempts.Try(a.Works, targets) != '1').Select(a => a.Name).ToList());
            await CloseArrived(listener);
            var results = new List<IsolationResult>();
            foreach (var kind in (ContainerKind[])[ContainerKind.Strict, ContainerKind.Ordinary])
            {
                // One that arrived after the count of the kind before is still that kind's.
                if (await CloseArrived(listener) > 0 && results.Count > 0) results[^1] = results[^1] with { Failure = Escaped };
                var result = await Try(kind, targets, notShown);
                // A connection that arrived counts, whatever the reader says about it.
                results.Add(await CloseArrived(listener) > 0 ? result with { Failure = Escaped } : result);
            }
            return (results, notShown);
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

    /// <summary>Closes the connections that wait, and says how many there were.</summary>
    private static async Task<int> CloseArrived(TcpListener listener)
    {
        var count = 0;
        for (; listener.Pending(); count++) (await listener.AcceptSocketAsync()).Dispose();
        return count;
    }

    private static async Task<IsolationResult> Try(ContainerKind kind, Attempts.Targets targets, IReadOnlyList<string> notShown)
    {
        var clock = Stopwatch.StartNew();
        IsolationResult Failed(string why) => new(kind, why, [], [], 0);
        try
        {
            // With its own folder, because readers that bring libraries along need theirs.
            using var reader = await Task.Run(() => Isolated.Start(Reader, Container, kind, Memory, Path.GetDirectoryName(Reader)));
            // The time allowed is for the program; how long Windows took to start it is not part of it.
            var started = clock.Elapsed;
            var (output, ready, code) = (new MemoryStream(), 0.0, (uint?)null);
            await reader.Exchange(Encoding.UTF8.GetBytes($"{targets.File}\n{targets.Port}\n{targets.Process}\n"), (from, exit) =>
            {
                var part = new byte[256];
                while (output.Length < 4096 && from.Read(part) is > 0 and var count)
                {
                    if (output.Length == 0) ready = clock.Elapsed.TotalMilliseconds;
                    output.Write(part, 0, count);
                }
                code = exit();
                return output;
            }, Patience);
            if (clock.Elapsed - started > Patience) code = null;
            var lines = Encoding.UTF8.GetString(output.ToArray()).Split('\n');
            if (code != 0)
            {
                // "ready", the attempts so far, and what follows the last line break.
                var at = lines.Length < 2 ? "開始前" : lines.Length - 2 < Attempts.All.Length ? $"「{Attempts.All[lines.Length - 2].Name}」時" : "最後";
                return Failed(code is { } number ? $"讀取程式在{at}結束，代碼 0x{number:X8}" : $"讀取程式在{at}沒有回應");
            }
            if (lines.Length != Attempts.All.Length + 3 || lines[0] != "ready" || lines[^2] != "end") return Failed("讀取程式的回覆不完整");
            var worked = Attempts.All.Where((_, i) => lines[i + 1] == "1").Select(a => a.Name).ToList();
            // A connection that is silently dropped gets no answer. There the port that listens is the witness.
            var unclear = Attempts.All.Where((a, i) => lines[i + 1] != "1" && (notShown.Contains(a.Name) || lines[i + 1] != "0" && a.Name != Attempts.Network)).Select(a => a.Name).ToList();
            return new(kind, null, worked, unclear, ready);
        }
        catch (IsolationException e) { return Failed($"無法啟動：步驟 {(int)e.Step}（{e.Step}），代碼 {e.NativeErrorCode}"); }
    }

    public static string Describe(IsolationResult result)
    {
        var name = result.Kind == ContainerKind.Strict ? "最嚴格" : "一般";
        if (result.Failure is not null) return $"{name}：不可用。{result.Failure}";
        var time = $"{result.Milliseconds:0} 毫秒後就緒";
        var refused = Attempts.All.Length - result.NotRefused.Count - result.Unclear.Count;
        if (!result.RefusedAll) return $"{name}：啟動了，但沒擋住：{string.Join("、", result.NotRefused)}（{time}）";
        var settings = result.Open ? "；讀得到登錄設定，這是 Windows 對這一種的設計" : "";
        if (!result.Holds) return $"{name}：擋下 {refused} 種越界動作，但這幾種無法判斷：{string.Join("、", result.Unclear)}{settings}（{time}）";
        return $"{name}：可用，{refused} 種越界動作{(result.Open ? "" : "全部")}被擋下{settings}（{time}）";
    }
}
