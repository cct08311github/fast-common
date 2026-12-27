using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Fast.Sandbox;

namespace Fast.Probe;

/// <summary>What one kind of container did on this computer.</summary>
internal sealed record IsolationResult(ContainerKind Kind, string? Failure, IReadOnlyList<string> NotRefused, double Milliseconds)
{
    /// <summary>It ran, and every attempt was refused that this kind has to refuse.</summary>
    public bool Holds => Failure is null && NotRefused.All(name => Open && name == Attempts.ReadSettings);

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
            while (listener.Pending()) (await listener.AcceptSocketAsync()).Dispose();
            var results = new List<IsolationResult>();
            foreach (var kind in (ContainerKind[])[ContainerKind.Strict, ContainerKind.Ordinary])
            {
                var result = await Try(kind, targets);
                // A connection that arrived counts, whatever the reader says about it.
                results.Add(listener.Pending() ? result with { Failure = "有網路連線從隔離區出來" } : result);
            }
            return (results, notShown);
        }
        finally
        {
            File.Delete(file);
            Isolated.Forget(Container);
        }
    }

    private static async Task<IsolationResult> Try(ContainerKind kind, Attempts.Targets targets)
    {
        var clock = Stopwatch.StartNew();
        IsolationResult Failed(string why) => new(kind, why, [], clock.Elapsed.TotalMilliseconds);
        try
        {
            using var reader = await Task.Run(() => Isolated.Start(Reader, Container, kind, Memory));
            var answer = await reader.Exchange(Encoding.UTF8.GetBytes($"{targets.File}\n{targets.Port}\n{targets.Process}\n"), 4096, Patience);
            var lines = Encoding.UTF8.GetString(answer.Output).Split('\n');
            if (!answer.Ended)
            {
                // "ready", the attempts so far, and what follows the last line break.
                var at = lines.Length < 2 ? "開始前" : lines.Length - 2 < Attempts.All.Length ? $"「{Attempts.All[lines.Length - 2].Name}」時" : "最後";
                return Failed(answer.Code is { } code ? $"讀取程式在{at}結束，代碼 0x{code:X8}" : $"讀取程式在{at}沒有回應");
            }
            if (lines.Length != Attempts.All.Length + 3 || lines[0] != "ready" || lines[^2] != "end") return Failed("讀取程式的回覆不完整");
            var worked = Attempts.All.Where((_, i) => lines[i + 1] == "1").Select(a => a.Name).ToList();
            return new(kind, null, worked, clock.Elapsed.TotalMilliseconds);
        }
        catch (IsolationException e) { return Failed($"無法啟動：步驟 {(int)e.Step}（{e.Step}），代碼 {e.NativeErrorCode}"); }
    }

    public static string Describe(IsolationResult result)
    {
        var name = result.Kind == ContainerKind.Strict ? "最嚴格" : "一般";
        if (result.Failure is not null) return $"{name}：不可用。{result.Failure}";
        var time = $"{result.Milliseconds:0} 毫秒";
        if (result.Holds && result.Open) return $"{name}：可用，{Attempts.All.Length - 1} 種越界動作被擋下；讀得到登錄設定，這是 Windows 對這一種的設計（{time}）";
        return result.Holds ? $"{name}：可用，{Attempts.All.Length} 種越界動作全部被擋下（{time}）" : $"{name}：啟動了，但沒擋住：{string.Join("、", result.NotRefused)}（{time}）";
    }
}
