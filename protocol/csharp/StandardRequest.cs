using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Fast.Protocol;

/// <summary>What a program does when it is started with --request (section 1).</summary>
[SupportedOSPlatform("windows")]
public sealed partial class StandardRequest
{
    private readonly FileStream _output;

    private StandardRequest(Request request, FileStream output) => (Request, _output) = (request, output);

    /// <summary>
    /// For the window of this program, which was not open yet. Who asked is not known here, as it did not come through the pipe.
    /// </summary>
    public Request Request { get; }

    /// <summary>
    /// Gives the answer that the caller waits for, also when the request cannot be carried out. Then the window is shown.
    /// Until then nothing in the program may print, not even a native library.
    /// </summary>
    public void Reply(Answer answer) => Write(_output, answer.ToText(Request.Id));

    /// <summary>
    /// Reads the request and, when this program is already open, passes it on. Without a request there is nothing left
    /// to do but to end with the exit code. Call this first when the program starts, before anything has used standard
    /// input or output. The program has neither from then on, and keeps both handles open until it ends.
    /// </summary>
    public static (StandardRequest? Request, int ExitCode) Read(FastProgram program, Func<string, bool> offered) =>
        Read(program, offered, Take);

    /// <param name="take">Takes standard input or output over, by its number.</param>
    internal static (StandardRequest? Request, int ExitCode) Read(FastProgram program, Func<string, bool> offered, Func<int, nint> take)
    {
        const int notAsked = 2, inputNumber = -10, outputNumber = -11, pipe = 3;
        var clock = Stopwatch.StartNew();
        FileStream source, answers;
        try
        {
            nint first = take(inputNumber), second = take(outputNumber);
            if (Kept(first) is not { } input || Kept(second) is not { } output || GetFileType(input) != pipe) return (null, notAsked);
            source = new FileStream(input, FileAccess.Read, 0);
            answers = new FileStream(output, FileAccess.Write, 0);
        }
        // Without a usable standard input and output, nobody has asked and nobody can be answered.
        catch (Exception e) when (e is Win32Exception or IOException or ArgumentException or UnauthorizedAccessException) { return (null, notAsked); }
        var most = offered("capture") ? Format.MostWithCapture : Format.Most;
        // A caller that does not close its end must not keep this program. The read cannot be called off: when the time is
        // up, it is left behind and there is only to end.
        var reading = Task.Run(() => source.ReceiveAll(most, CancellationToken.None));
        var left = PipeClient.Exchange - clock.Elapsed;
        byte[]? text;
        try { text = reading.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException) { return (null, notAsked); }
        var (request, id, code) = text is null ? (null, "", Code.TooLarge) : Protocol.Request.Read(text, offered);
        if (request is null)
        {
            Write(answers, new Answer(code).ToText(id));
            return (null, 0);
        }
        var passed = Task.Run(() => PipeClient.PassOn(program, Environment.ProcessPath!, text!, id, PipeClient.LimitOf(request), TimeSpan.FromSeconds(2))).GetAwaiter().GetResult();
        // A raised one has no pipe: it may run all the same, and would stay unlocked.
        var unlocked = request.Action is LockAction && passed.Delivery == Delivery.NotRunning && AnotherOneRuns();
        if (passed.Delivery == Delivery.NotRunning && !unlocked) return (new(request, answers), 0);
        // Only without an answer was something sent: the caller must not take that for refused.
        Write(answers, (passed.Answer ?? new(passed.Delivery == Delivery.NoAnswer ? Code.NoAnswer : Code.Busy)).ToText(id));
        return (null, 0);
    }

    /// <summary>Whether another process with the file name of this program runs. True also when that cannot be told.</summary>
    private static bool AnotherOneRuns()
    {
        try
        {
            var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath!));
            var another = found.Any(process => process.Id != Environment.ProcessId);
            foreach (var process in found) process.Dispose();
            return another;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return true; }
    }

    /// <summary>
    /// Writes the text with its length in front, which tells the caller where it ends. A caller that does not read does
    /// not keep this program longer than an exchange may take.
    /// </summary>
    private static void Write(FileStream output, byte[] text)
    {
        // The write cannot be called off, so it gets a thread, which is left behind when the time is up.
        var writing = new Thread(() =>
        {
            try { output.Send(text, CancellationToken.None).GetAwaiter().GetResult(); }
            // A caller that is gone does not matter to the window, and nothing may end the program from this thread.
            catch (Exception) { }
        }) { IsBackground = true };
        writing.Start();
        writing.Join(PipeClient.Exchange);
    }

    /// <summary>Takes standard input or output over: code that asks for it later is told that there is none.</summary>
    private static nint Take(int number)
    {
        var handle = GetStdHandle(number);
        if (SetStdHandle(number, 0) == 0) throw new Win32Exception();
        return handle;
    }

    /// <summary>
    /// A file for a handle that was taken over, which no program started later gets. It is never closed: C runtimes,
    /// Console and other libraries in the program note its number by themselves, and once the number of a closed handle
    /// belongs to a file, what they write would end up in that file. Null when there is no handle.
    /// </summary>
    private static SafeFileHandle? Kept(nint handle)
    {
        const uint inherit = 1;
        if (handle is 0 or -1) return null;
        if (SetHandleInformation(handle, inherit, 0) == 0) throw new Win32Exception();
        return new SafeFileHandle(handle, ownsHandle: false);
    }

    [LibraryImport("kernel32")] private static partial nint GetStdHandle(int number);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetStdHandle(int number, nint handle);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetHandleInformation(nint handle, uint what, uint flags);
    [LibraryImport("kernel32")] private static partial int GetFileType(SafeFileHandle file);
}
