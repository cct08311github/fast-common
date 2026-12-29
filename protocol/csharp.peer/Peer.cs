using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Fast.Protocol;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// Takes `word` and, slowly, `status`, says which way the request came, under which id and, through the pipe, from which
// process, and ends by itself: after 60 s, or once it has answered a request with the id "end" that came through the
// pipe, so that a test leaves none behind. It takes `lock` as well, and with `--wait` it only runs until its input ends.
// With FAST_PEER_KEPT set the answer to --request also says of which kind the two handles that it was given are then.
// With FAST_PEER_SAYS set it answers --request without reading it and writes to standard output itself: "whole" says
// something on standard error, gives an answer and stays 20 s, "more" goes on after the answer, "long" says more than
// allowed and stays, and "cut" and "plain" end after half of an answer and after one without its length.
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
    case ["--request"] when Environment.GetEnvironmentVariable("FAST_PEER_SAYS") is { } says:
    {
        Console.Error.Write("peer");
        Console.Error.Flush();
        var text = new Answer(Code.Taken).ToText("r1");
        var length = BitConverter.GetBytes(says == "long" ? int.MaxValue : text.Length);
        using var output = new FileStream(new SafeFileHandle(GetStdHandle(-11), false), FileAccess.Write, 0);
        output.Write(says switch
        {
            "plain" => text,
            "cut" => [.. length, .. text.AsSpan(0, text.Length / 2)],
            "more" => [.. length, .. text, .. "more"u8],
            _ => [.. length, .. text],
        });
        if (says is not ("cut" or "plain")) Thread.Sleep(20_000);
        return 0;
    }
    case ["--request"]:
        nint[] given = [GetStdHandle(-10), GetStdHandle(-11)];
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
            var answer = Peer.CameBy("start", request.Request);
            if (Environment.GetEnvironmentVariable("FAST_PEER_KEPT") is not null)
                answer.Result!["kept"] = new JsonArray([.. given.Select(handle => (JsonNode)GetFileType(handle))]);
            request.Reply(answer);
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
    private static extern int GetFileType(nint file);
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
