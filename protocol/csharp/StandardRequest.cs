using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Fast.Protocol;

/// <summary>What a program does when it is started with --request (section 1).</summary>
[SupportedOSPlatform("windows")]
public sealed partial class StandardRequest
{
    private readonly string _id;
    private readonly FileStream _output;

    private StandardRequest(RequestAction action, string id, FileStream output) => (Action, _id, _output) = (action, id, output);

    /// <summary>For the window of this program, which was not open yet.</summary>
    public RequestAction Action { get; }

    /// <summary>Gives the answer that the caller waits for. Then the window is shown.</summary>
    public void Reply(Answer answer) => Write(_output, answer.ToText(_id));

    /// <summary>
    /// Reads the request and, when this program is already open, passes it on. Without a request there is nothing left
    /// to do but to end with the exit code.
    /// </summary>
    public static (StandardRequest? Request, int ExitCode) Read(FastProgram program, Func<string, bool> offered)
    {
        const int notAsked = 2, inputNumber = -10, outputNumber = -11, pipe = 3;
        var (input, output) = (Take(inputNumber), Take(outputNumber));
        if (input is null || output is null || GetFileType(input) != pipe) return (null, notAsked);
        byte[]? text;
        try
        {
            using var stream = new FileStream(input, FileAccess.Read, 0);
            text = stream.ReceiveAll(offered("capture") ? Format.MostWithCapture : Format.Most, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (IOException) { return (null, notAsked); }
        var answers = new FileStream(output, FileAccess.Write, 0);
        var (request, id, code) = text is null ? (null, "", Code.TooLarge) : Protocol.Request.Read(text, offered);
        if (request is null)
        {
            Write(answers, new Answer(code).ToText(id));
            return (null, 0);
        }
        var passed = Task.Run(() => PipeClient.PassOn(program, Environment.ProcessPath!, text!, id, PipeClient.Exchange, TimeSpan.FromSeconds(2))).GetAwaiter().GetResult();
        if (passed.Delivery == Delivery.NotRunning) return (new(request.Action, id, answers), 0);
        Write(answers, (passed.Answer ?? new(Code.Busy)).ToText(id));
        return (null, 0);
    }

    /// <summary>Closing tells the caller that the answer is complete.</summary>
    private static void Write(FileStream output, byte[] text)
    {
        try
        {
            using (output) output.Write(text);
        }
        catch (IOException)
        {
            // A caller that is gone does not matter to the window.
        }
    }

    /// <summary>
    /// Takes standard input or output over: nothing else in this program uses it from now on, and no program started
    /// later gets it. Otherwise the caller would never see the end of the answer.
    /// </summary>
    private static SafeFileHandle? Take(int number)
    {
        var handle = GetStdHandle(number);
        if (SetStdHandle(number, 0) == 0) throw new Win32Exception();
        if (handle is 0 or -1) return null;
        const uint inherit = 1;
        return SetHandleInformation(handle, inherit, 0) != 0 ? new SafeFileHandle(handle, true) : throw new Win32Exception();
    }

    [LibraryImport("kernel32")] private static partial nint GetStdHandle(int number);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetStdHandle(int number, nint handle);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetHandleInformation(nint handle, uint what, uint flags);
    [LibraryImport("kernel32")] private static partial int GetFileType(SafeFileHandle file);
}
