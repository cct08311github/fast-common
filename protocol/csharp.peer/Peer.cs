using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Fast.Protocol;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// Takes `word` and, slowly, `status`, says which way the request came, under which id and, through the pipe, from which
// process, and ends by itself: after 60 s, or once it has answered a request with the id "end" that came through the
// pipe, so that a test leaves none behind. It takes `lock` as well, and with `--wait` it only runs until its input ends.
// With FAST_PEER_CRT set it says after --request what became of the handles that the C runtime noted, writes through
// them, and stays 20 s; "shared" gives the runtime the handle of standard output for standard error first.
// With FAST_PEER_DEAF set it answers --request without reading it, says something on standard error and stays 20 s.
if (!OperatingSystem.IsWindows()) return 1;
var me = new Peer();
switch (args)
{
    case ["--capabilities"]:
        Console.WriteLine(Format.Capabilities(FastProgram.FastPdf, "1.0.0", "word", "status"));
        return 0;
    case ["--wait"]:
        Console.OpenStandardInput().CopyTo(Stream.Null);
        return 0;
    case ["--request"] when Environment.GetEnvironmentVariable("FAST_PEER_DEAF") is not null:
        Console.Error.Write("peer");
        Console.Error.Flush();
        // Owned here, so that closing it ends the output.
        using (var output = new FileStream(new SafeFileHandle(GetStdHandle(-11), true), FileAccess.Write, 0))
            output.Write(new Answer(Code.Taken).ToText("deaf"));
        Thread.Sleep(20_000);
        return 0;
    case ["--request"] when Environment.GetEnvironmentVariable("FAST_PEER_CRT") is { } crt:
    {
        if (crt == "shared")
        {
            _ = Close(2);
            if (OpenOsfHandle(GetStdHandle(-11), 0) != 2) return 3;
        }
        var noted = new[] { GetOsfHandle(0), GetOsfHandle(1), GetOsfHandle(2) };
        var (asked, code) = StandardRequest.Read(FastProgram.FastPdf, me.Offers);
        if (asked is null) return code;
        var turned = new JsonArray([.. noted.Select((handle, number) => (JsonNode)(GetOsfHandle(number) != handle))]);
        // Before the answer, while the pipe is open: what got into it would stand in front of the answer.
        var written = new JsonArray(Write(1, "crt"u8.ToArray(), 3), Write(2, "crt"u8.ToArray(), 3));
        asked.Reply(new(Code.Taken, Result: new JsonObject { ["turned"] = turned, ["written"] = written }));
        Thread.Sleep(20_000);
        return 0;
    }
    case ["--request"]:
        var (request, exitCode) = StandardRequest.Read(FastProgram.FastPdf, me.Offers);
        if (request is null) return exitCode;
        // No window after `lock`.
        if (request.Request.Action is LockAction)
        {
            request.Reply(Peer.CameBy("start", request.Request));
            return 0;
        }
        using (new PipeServer(FastProgram.FastPdf, me))
        {
            request.Reply(Peer.CameBy("start", request.Request));
            // The answer is on its way, and disposing of the server would cut it off.
            if (me.Ended.Task.Wait(60_000)) Thread.Sleep(2000);
        }
        return 0;
    default:
        return 1;
}

internal static partial class Program
{
    [DllImport("kernel32")]
    private static extern nint GetStdHandle(int number);
    [DllImport("ucrtbase", EntryPoint = "_get_osfhandle", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint GetOsfHandle(int number);
    [DllImport("ucrtbase", EntryPoint = "_open_osfhandle", CallingConvention = CallingConvention.Cdecl)]
    private static extern int OpenOsfHandle(nint handle, int how);
    [DllImport("ucrtbase", EntryPoint = "_write", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Write(int number, byte[] bytes, int count);
    [DllImport("ucrtbase", EntryPoint = "_close", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Close(int number);
}

internal sealed class Peer : IReceiver
{
    public TaskCompletionSource Ended { get; } = new();

    public static Answer CameBy(string way, Request request, int? caller = null)
    {
        var result = new JsonObject { ["way"] = way, ["id"] = request.Id };
        if (caller is { } id) result["caller"] = id;
        // More than the buffer of a pipe holds, for a caller that does not read.
        if (request.Action is WordAction { Files.Count: > 100 }) result["big"] = new string('x', 200_000);
        return new(Code.Taken, Result: result);
    }

    public bool Offers(string action) => action is "word" or "status" or "lock";

    public async ValueTask<Answer> Take(Request request, int caller)
    {
        // Longer than a caller waits for `status`.
        if (request.Action is StatusAction) await Task.Delay(3000);
        if (request.Id == "end") Ended.TrySetResult();
        return CameBy("pipe", request, caller);
    }
}
