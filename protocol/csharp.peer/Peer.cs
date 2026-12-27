using System.Text.Json.Nodes;
using Fast.Protocol;

// Takes `word` and, slowly, `status`, says which way the request came and under which id, and ends by itself.
if (!OperatingSystem.IsWindows()) return 1;
var me = new Peer();
switch (args)
{
    case ["--capabilities"]:
        Console.WriteLine(Format.Capabilities(FastProgram.FastPdf, "1.0.0", "word", "status"));
        return 0;
    case ["--request"]:
        var (request, exitCode) = StandardRequest.Read(FastProgram.FastPdf, me.Offers);
        if (request is null) return exitCode;
        using (new PipeServer(FastProgram.FastPdf, me))
        {
            request.Reply(Peer.CameBy("start", request.Request));
            Thread.Sleep(10_000);
        }
        return 0;
    default:
        return 1;
}

internal sealed class Peer : IReceiver
{
    public static Answer CameBy(string way, Request request) => new(Code.Taken, Result: new JsonObject { ["way"] = way, ["id"] = request.Id });

    public bool Offers(string action) => action is "word" or "status";

    public async ValueTask<Answer> Take(Request request)
    {
        // Longer than a caller waits for `status`.
        if (request.Action is StatusAction) await Task.Delay(3000);
        return CameBy("pipe", request);
    }
}
