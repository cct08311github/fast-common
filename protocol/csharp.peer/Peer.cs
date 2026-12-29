using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Fast.Protocol;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// Takes `word` and, slowly, `status`, says which way the request came, under which id and, through the pipe, from which
// process, and ends by itself: after 60 s, or once it has answered a request with the id "end" that came through the
// pipe, so that a test leaves none behind. It takes `lock` as well, and with `--wait` it only runs until its input ends.
// With FAST_PEER_CRT set it loads the shared C runtimes, says after --request for each what became of the handles that
// it noted, writes through them, and stays 20 s; "shared" gives each the handle of standard output for standard error.
// With FAST_PEER_CRT_LATE naming a copy of a C runtime it loads that one afterwards and says what it noted.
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
        CRuntime[] runtimes = [new("ucrtbase.dll"), new("msvcrt.dll")];
        if (crt == "shared")
        {
            var output = GetStdHandle(-11);
            // All are closed before any takes the other handle: nothing may get the closed number in between.
            foreach (var runtime in runtimes) _ = runtime.Close(2);
            foreach (var runtime in runtimes)
                if (runtime.OpenOsfHandle(output, 0) != 2) return 3;
            if (SetStdHandle(-12, output) == 0) return 3;
        }
        var noted = runtimes.Select(r => r.Handles()).ToArray();
        var (asked, code) = StandardRequest.Read(FastProgram.FastPdf, me.Offers);
        if (asked is null) return code;
        // Written before the answer, while the pipe is open: what got into it would stand in front of the answer.
        var said = new JsonArray([.. runtimes.Select((r, i) => (JsonNode)new JsonObject
        {
            ["turned"] = new JsonArray([.. r.Handles().Select((handle, number) => (JsonNode)(handle != noted[i][number]))]),
            ["written"] = new JsonArray(r.Write(1, "crt"u8.ToArray(), 3), r.Write(2, "crt"u8.ToArray(), 3)),
        })]);
        var result = new JsonObject { ["runtimes"] = said };
        if (Environment.GetEnvironmentVariable("FAST_PEER_CRT_LATE") is { } late)
            result["late"] = new JsonArray([.. new CRuntime(late).Handles().Select(handle => (JsonNode)(long)handle)]);
        asked.Reply(new(Code.Taken, Result: result));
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
    [DllImport("kernel32")]
    private static extern int SetStdHandle(int number, nint handle);
}

/// <summary>A shared C runtime of Windows, loaded now if it was not yet.</summary>
internal sealed class CRuntime(string name)
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate nint GetOsfHandleOf(int number);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int OpenOsfHandleOf(nint handle, int how);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int WriteTo(int number, byte[] bytes, int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int CloseOf(int number);

    private readonly nint _module = NativeLibrary.Load(name, typeof(CRuntime).Assembly, DllImportSearchPath.System32);

    private T Find<T>(string function) => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_module, function));

    public OpenOsfHandleOf OpenOsfHandle => Find<OpenOsfHandleOf>("_open_osfhandle");
    public WriteTo Write => Find<WriteTo>("_write");
    public CloseOf Close => Find<CloseOf>("_close");

    public nint[] Handles()
    {
        var get = Find<GetOsfHandleOf>("_get_osfhandle");
        return [get(0), get(1), get(2)];
    }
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
