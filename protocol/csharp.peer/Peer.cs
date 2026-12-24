using System.Text.Json.Nodes;
using Fast.Protocol;

// Takes `word`, says which way the request came, and ends by itself.
if (!OperatingSystem.IsWindows()) return 1;
var me = new Peer();
switch (args)
{
    case ["--capabilities"]:
        Console.WriteLine(Format.Capabilities(FastProgram.FastPdf, "1.0.0", "word"));
        return 0;
    case ["--request"]:
        var (request, exitCode) = StandardRequest.Read(FastProgram.FastPdf, me.Offers);
        if (request is null) return exitCode;
        using (new PipeServer(FastProgram.FastPdf, me))
        {
            request.Reply(Peer.CameBy("start"));
            Thread.Sleep(6000);
        }
        return 0;
    default:
        return 1;
}

internal sealed class Peer : IReceiver
{
    public static Answer CameBy(string way) => new(Code.Taken, Result: new JsonObject { ["way"] = way });

    public bool Offers(string action) => action == "word";

    public ValueTask<Answer> Take(RequestAction action) => new(CameBy("pipe"));
}
