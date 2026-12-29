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

    /// <summary>Gives the answer that the caller waits for. Then the window is shown.</summary>
    public void Reply(Answer answer) => Write(_output, answer.ToText(Request.Id));

    /// <summary>
    /// Reads the request and, when this program is already open, passes it on. Without a request there is nothing left
    /// to do but to end with the exit code. Call this first when the program starts, before anything has asked for
    /// standard input, output or error: a writer or handle that was got before must not be used any more. What the C
    /// runtime has noted of them itself is turned to NUL too.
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
            // A Console.In or Console.Out that was asked for before holds on to a number that is closed later, so that
            // reading or writing could meet a file that got the number since.
            Console.SetIn(TextReader.Null);
            Console.SetOut(TextWriter.Null);
            // Before anything can close them.
            LeaveSharedError(first, second);
            LeaveRuntimeHandles(first, second);
            var (input, output) = Owners(first, second);
            if (input is null || output is null || GetFileType(input) != pipe) return (null, notAsked);
            source = new FileStream(input, FileAccess.Read, 0);
            answers = new FileStream(output, FileAccess.Write, 0);
        }
        // Without a usable standard input and output, nobody has asked and nobody can be answered.
        catch (Exception e) when (e is Win32Exception or IOException or ArgumentException or UnauthorizedAccessException) { return (null, notAsked); }
        var most = offered("capture") ? Format.MostWithCapture : Format.Most;
        // A caller that does not close its end must not keep this program. The read cannot be called off, and closing
        // the stream under it could hang: when the time is up, both are left behind and there is only to end.
        var reading = Task.Run(async () =>
        {
            using var stream = source;
            return await stream.ReceiveAll(most, CancellationToken.None);
        });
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
    /// Closing tells the caller that the answer is complete. A caller that does not read does not keep this program
    /// longer than an exchange may take.
    /// </summary>
    private static void Write(FileStream output, byte[] text)
    {
        // The write cannot be called off, so it gets a thread, which is left behind when the time is up.
        var writing = new Thread(() =>
        {
            try
            {
                using (output) output.Write(text);
            }
            // A caller that is gone does not matter to the window, and nothing may end the program from this thread.
            catch (Exception) { }
        }) { IsBackground = true };
        writing.Start();
        writing.Join(PipeClient.Exchange);
    }

    /// <summary>Takes standard input or output over: nothing else in this program uses it from now on.</summary>
    private static nint Take(int number)
    {
        var handle = GetStdHandle(number);
        if (SetStdHandle(number, 0) == 0) throw new Win32Exception();
        return handle;
    }

    /// <summary>
    /// A caller may give one handle as standard output, or input, and as standard error. Its number would go to whatever
    /// is opened after it is closed, and an error message with it, so this program then has no standard error.
    /// </summary>
    private static void LeaveSharedError(nint input, nint output)
    {
        const int errorNumber = -12;
        var error = GetStdHandle(errorNumber);
        if (error != input && error != output) return;
        // There is nothing to do when this fails.
        _ = SetStdHandle(errorNumber, 0);
        // A Console.Error that was asked for before holds on to the number.
        Console.SetError(TextWriter.Null);
    }

    /// <summary>What it takes to replace a note of one C runtime.</summary>
    private unsafe struct Runtime
    {
        public delegate* unmanaged[Cdecl]<int, nint> GetOsfHandle;
        public delegate* unmanaged[Cdecl]<byte*, int, int> Open;
        public delegate* unmanaged[Cdecl]<int, int, int> Dup2;
        public delegate* unmanaged[Cdecl]<int, int> Close;
    }

    /// <summary>
    /// The shared C runtime of this name, when the process has loaded it. It is not loaded for this: one that comes later
    /// notes no handle.
    /// </summary>
    private static unsafe Runtime? Loaded(string name)
    {
        var module = GetModuleHandleW(name);
        if (module == 0) return null;
        nint Find(string function) => NativeLibrary.TryGetExport(module, function, out var found) ? found : throw new Win32Exception();
        return new Runtime
        {
            GetOsfHandle = (delegate* unmanaged[Cdecl]<int, nint>)Find("_get_osfhandle"),
            Open = (delegate* unmanaged[Cdecl]<byte*, int, int>)Find("_open"),
            Dup2 = (delegate* unmanaged[Cdecl]<int, int, int>)Find("_dup2"),
            Close = (delegate* unmanaged[Cdecl]<int, int>)Find("_close"),
        };
    }

    /// <summary>
    /// Each C runtime notes the handles of standard input, output and error when it is loaded, and C and C++ code writes
    /// through those notes. Where a note of a runtime that the process has loaded holds a handle that is closed later,
    /// NUL takes its place.
    /// </summary>
    // A runtime that is loaded after this notes none. A DLL that was loaded before and has a runtime of its own inside
    // keeps its notes, which cannot be reached from here. The native build of .NET links ucrtbase.dll, not a copy of it.
    private static unsafe void LeaveRuntimeHandles(nint input, nint output)
    {
        const int inputNumber = -10, outputNumber = -11, errorNumber = -12;
        Runtime?[] runtimes = [Loaded("ucrtbase.dll"), Loaded("msvcrt.dll")];
        // A C runtime of a console program sets the standard handles along; they are set back to what they are now.
        var error = GetStdHandle(errorNumber);
        var turned = false;
        foreach (var runtime in runtimes)
        {
            if (runtime is not { } one) continue;
            for (var number = 0; number < 3; number++)
            {
                var handle = one.GetOsfHandle(number);
                // -2 stands for none.
                if (handle is 0 or -1 or -2 || handle != input && handle != output) continue;
                TurnToNul(one, number, handle);
                turned = true;
            }
        }
        if (turned && (SetStdHandle(inputNumber, 0) == 0 || SetStdHandle(outputNumber, 0) == 0 || SetStdHandle(errorNumber, error) == 0))
            throw new Win32Exception();
    }

    /// <summary>The handle stays open: the C runtime closes it on the way, which is refused while it is protected.</summary>
    private static unsafe void TurnToNul(Runtime runtime, int number, nint handle)
    {
        const uint protect = 2;
        const int readOnly = 0, writeOnly = 1, noInherit = 0x80, binary = 0x8000;
        if (GetHandleInformation(handle, out var flags) == 0 || SetHandleInformation(handle, protect, protect) == 0) throw new Win32Exception();
        bool done;
        try
        {
            int nul;
            fixed (byte* path = "NUL\0"u8) nul = runtime.Open(path, (number == 0 ? readOnly : writeOnly) | binary | noInherit);
            // The C runtime ignores that it could not close the handle.
            done = nul >= 0 && runtime.Dup2(nul, number) == 0;
            if (nul >= 0) _ = runtime.Close(nul);
        }
        finally
        {
            // A handle that stayed protected could not be closed, and the caller would wait for the end of the answer.
            if (SetHandleInformation(handle, protect, flags & protect) == 0) throw new Win32Exception();
        }
        if (!done) throw new Win32Exception();
    }

    /// <summary>
    /// One owner for each of the two. Both can be the same handle, which must not be closed twice. No program started
    /// later gets either; otherwise the caller would never see the end of the answer.
    /// </summary>
    internal static (SafeFileHandle? Input, SafeFileHandle? Output) Owners(nint input, nint output)
    {
        if (output == input && output is not (0 or -1))
        {
            const nint thisProcess = -1;
            const uint sameAccess = 2;
            if (DuplicateHandle(thisProcess, input, thisProcess, out output, 0, 0, sameAccess) == 0) throw new Win32Exception();
        }
        return (Own(input), Own(output));

        static SafeFileHandle? Own(nint handle)
        {
            if (handle is 0 or -1) return null;
            const uint inherit = 1;
            return SetHandleInformation(handle, inherit, 0) != 0 ? new SafeFileHandle(handle, true) : throw new Win32Exception();
        }
    }

    [LibraryImport("kernel32")] private static partial nint GetStdHandle(int number);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetStdHandle(int number, nint handle);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetHandleInformation(nint handle, uint what, uint flags);
    [LibraryImport("kernel32")] private static partial int GetFileType(SafeFileHandle file);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetHandleInformation(nint handle, out uint flags);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string name);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int DuplicateHandle(nint fromProcess, nint handle, nint toProcess, out nint copy, uint access, int inherit, uint options);
}
