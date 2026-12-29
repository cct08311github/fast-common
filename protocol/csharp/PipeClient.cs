using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Fast.Protocol;

/// <summary>How far a request got. Only after <see cref="NotRunning"/> may the same request be sent in the other way.</summary>
public enum Delivery
{
    /// <summary>There is an answer.</summary>
    Answered,

    /// <summary>The program has no pipe. Nothing was sent.</summary>
    NotRunning,

    /// <summary>The pipe is not one to send to, or this program may not ask. Nothing was sent.</summary>
    NotAllowed,

    /// <summary>Nothing was sent: the receiver would refuse this request, with the code in the answer.</summary>
    Invalid,

    /// <summary>Nothing was sent, for another reason, such as a program file that cannot be started.</summary>
    NotSent,

    /// <summary>
    /// The request was sent, but no proper answer came, neither from the program nor, when a started one passed the
    /// request on, from the open one. It must not be sent again.
    /// </summary>
    NoAnswer,
}

/// <param name="Answer">Only for <see cref="Delivery.Answered"/> and <see cref="Delivery.Invalid"/>.</param>
public readonly record struct Reply(Delivery Delivery, Answer? Answer = null);

/// <summary>The asking end: through the pipe, or by starting the program (sections 1 and 7).</summary>
[SupportedOSPlatform("windows")]
public static partial class PipeClient
{
    /// <summary>For a whole exchange through the pipe.</summary>
    internal static readonly TimeSpan Exchange = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(1), Starting = TimeSpan.FromSeconds(15);

    /// <summary>Asks a program that is open.</summary>
    /// <param name="file">The program file that is meant.</param>
    public static async Task<Reply> Ask(FastProgram program, string file, Request request)
    {
        var (text, code) = request.ToText();
        if (text is null) return new(Delivery.Invalid, new(code));
        return await PassOn(program, file, text, request.Id, LimitOf(request), Exchange);
    }

    /// <summary>For the exchange through the pipe, which is shorter for what is asked while someone waits.</summary>
    internal static TimeSpan LimitOf(Request request) => request.Action is StatusAction or SearchAction ? Quick : Exchange;

    /// <summary>Starts a program that is not open and gives it the request.</summary>
    /// <remarks>
    /// The started program inherits every handle of this one that is marked inheritable, as <see cref="Process"/> has no
    /// way to name only some. So the caller must leave none open: the other program would hold on to it.
    /// </remarks>
    public static Task<Reply> StartWith(string file, Request request) => StartWith(file, request, Identity.OfThisProgram);

    internal static async Task<Reply> StartWith(string file, Request request, Func<Identity> identity)
    {
        var (text, code) = request.ToText();
        if (text is null) return new(Delivery.Invalid, new(code));
        if (Me(identity) is not { } me) return new(Delivery.NotSent);
        if (me.Raised) return new(Delivery.NotAllowed);
        var (started, output) = await Run(file, "--request", text, (printed, stop) => printed.Receive(Format.Most, stop));
        if (!started) return new(Delivery.NotSent);
        return output is not null && Answer.ReadFromStarted(output, request.Id) is { } answer ? new(Delivery.Answered, answer) : new(Delivery.NoAnswer);
    }

    /// <summary>
    /// Which actions a program offers, for a version that is known to support the question. Null when it does not say,
    /// and without starting it when this program is raised or cannot tell who it runs as.
    /// </summary>
    /// <remarks>The started program inherits handles as with <see cref="StartWith(string, Request)"/>.</remarks>
    public static Task<IReadOnlyList<string>?> CapabilitiesOf(FastProgram program, string file) => CapabilitiesOf(program, file, Identity.OfThisProgram);

    internal static async Task<IReadOnlyList<string>?> CapabilitiesOf(FastProgram program, string file, Func<Identity> identity)
    {
        if (Me(identity) is not { Raised: false }) return null;
        var (_, output) = await Run(file, "--capabilities", [], (printed, stop) => printed.ReceiveAll(Format.Most, stop));
        return output is null ? null : Format.ActionsIn(output, program);
    }

    /// <summary>Sends a text that is known to be a proper request.</summary>
    /// <param name="patience">For reaching a pipe that is busy.</param>
    /// <param name="identity">Who this program runs as; <see cref="Identity.OfThisProgram"/> when not given.</param>
    internal static async Task<Reply> PassOn(
        FastProgram program, string file, byte[] text, string id, TimeSpan limit, TimeSpan patience, Func<Identity>? identity = null)
    {
        var sent = false;
        try
        {
            if (Me(identity ?? Identity.OfThisProgram) is not { } me) return new(Delivery.NotSent);
            if (me.Raised) return new(Delivery.NotAllowed);
            using var clock = new CancellationTokenSource(limit);
            var handle = await Open($@"\\.\pipe\{me.PipeOf(program)}", limit < patience ? limit : patience);
            if (handle is null) return new(Delivery.NotRunning);
            await using var pipe = new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
            if (!IsTheOneMeant(handle, me, file)) return new(Delivery.NotAllowed);
            // Nothing has gone out yet, so a time that is up by now is not an answer that stayed out.
            clock.Token.ThrowIfCancellationRequested();
            // From here on it may have arrived.
            sent = true;
            await pipe.Send(text, clock.Token);
            if (await pipe.Receive(Format.Most, clock.Token) is { } answer && Answer.Read(answer, id) is { } read) return new(Delivery.Answered, read);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or Win32Exception or UnauthorizedAccessException or ArgumentException) { }
        return new(sent ? Delivery.NoAnswer : Delivery.NotSent);
    }

    /// <summary>Null when Windows does not say who this program runs as, in whatever way it fails.</summary>
    private static Identity? Me(Func<Identity> identity)
    {
        try { return identity(); }
        catch (Exception) { return null; }
    }

    /// <summary>Null when there is no such pipe.</summary>
    private static async Task<SafePipeHandle?> Open(string name, TimeSpan patience)
    {
        // The other end may find out who asks, but not act in that name.
        const uint readAndWrite = 0xC0000000, openExisting = 3, overlapped = 0x40000000, identifyOnly = 0x00100000 | 0x00010000;
        const int notFound = 2, busy = 231;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var pipe = CreateFileW(name, readAndWrite, 0, 0, openExisting, overlapped | identifyOnly, 0);
            if (!pipe.IsInvalid) return pipe;
            var error = Marshal.GetLastPInvokeError();
            pipe.Dispose();
            if (error == notFound) return null;
            if (error != busy || clock.Elapsed > patience) throw new Win32Exception(error);
            await Task.Delay(20);
        }
    }

    /// <summary>Everything that is looked at before the first byte.</summary>
    private static unsafe bool IsTheOneMeant(SafePipeHandle pipe, Identity me, string file)
    {
        var (owner, integrity) = Identity.OwnerOf(pipe);
        if (owner != me.Sid || integrity < me.Integrity) return false;
        if (GetNamedPipeServerProcessId(pipe, out var id) == 0) throw new Win32Exception();
        const uint query = 0x1000;
        using var process = OpenProcess(query, 0, id);
        var path = new char[32_768];
        var length = (uint)path.Length;
        fixed (char* place = path)
            if (process.IsInvalid || QueryFullProcessImageNameW(process, 0, place, ref length) == 0) throw new Win32Exception();
        if (!IsSameFile(LookAt(new string(path, 0, (int)length)), LookAt(file))) return false;
        // If this is refused, the window blinks instead of coming to the front.
        _ = AllowSetForegroundWindow(id);
        return true;
    }

    /// <summary>What Windows says of a file, asked through an open handle of it.</summary>
    /// <param name="FinalPath">The normalized path with a drive letter.</param>
    internal readonly record struct Seen(FileIdInformation? Identity, string? FinalPath);

    /// <summary>Nothing is said of a file that cannot be opened.</summary>
    private static unsafe Seen LookAt(string file)
    {
        try
        {
            using var handle = File.OpenHandle(file, share: FileShare.ReadWrite | FileShare.Delete);
            const int fileIdInfo = 18;
            const uint normalizedWithDriveLetter = 0;
            FileIdInformation? identity = GetFileInformationByHandleEx(handle, fileIdInfo, out var found, (uint)sizeof(FileIdInformation)) != 0 ? found : null;
            var path = new char[32_768];
            uint length;
            fixed (char* place = path) length = GetFinalPathNameByHandleW(handle, place, (uint)path.Length, normalizedWithDriveLetter);
            // Zero for a failure, and the length that is needed when the buffer is too small.
            return new(identity, length > 0 && length < path.Length ? new string(path, 0, (int)length) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return default; }
    }

    /// <summary>
    /// Two known identities decide alone. All zeros and all f mean "not known" (section 5); some file systems give none.
    /// Then both final paths must be told and be equal, where only the case of A to Z does not count. This avoids mistakes
    /// and is no protection.
    /// </summary>
    internal static bool IsSameFile(Seen a, Seen b)
    {
        static (ulong, ulong, ulong)? Known(FileIdInformation? identity) =>
            identity is { Volume: not (0 or ulong.MaxValue) } x && (x.IdFirst, x.IdLast) is not ((0, 0) or (ulong.MaxValue, ulong.MaxValue))
                ? (x.Volume, x.IdFirst, x.IdLast) : null;
        static char Lower(char c) => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c;

        if (Known(a.Identity) is { } first && Known(b.Identity) is { } second) return first == second;
        return a.FinalPath is { } x && b.FinalPath is { } y && x.Select(Lower).SequenceEqual(y.Select(Lower));
    }

    /// <summary>
    /// Runs a program with one argument and collects what it prints. It is not ended: with --request it goes on as the
    /// window, and so it starts in its own folder and does not hold on to the one of this program.
    /// The output counts once it is complete, also when the program has not read all of its input.
    /// No output when it takes too long, is cut off or is too much; two threads and the pipes then stay until it closes them.
    /// </summary>
    /// <param name="receive">Reads the output, as far as it goes.</param>
    private static async Task<(bool Started, byte[]? Output)> Run(
        string file, string argument, byte[] input, Func<Stream, CancellationToken, Task<byte[]?>> receive)
    {
        if (!Path.IsPathFullyQualified(file)) return (false, null);
        using var process = new Process();
        process.StartInfo = new(file, [argument]) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) };
        try { StartWithoutError(process); }
        catch (Win32Exception) { return (false, null); }
        using var clock = new CancellationTokenSource(Starting);
        // Taken now: the tasks below may first run after the clock is disposed of, which can then not be asked for it.
        var time = clock.Token;
        // Not waited for: a program may answer without having read everything. Taken here, as the process is disposed of
        // on return while the writing may go on.
        var writing = process.StandardInput.BaseStream;
        _ = Task.Run(async () =>
        {
            try
            {
                await using var pipe = writing;
                await pipe.WriteAsync(input, time);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { }
        });
        var printed = process.StandardOutput.BaseStream;
        var collecting = Task.Run(async () =>
        {
            // This end is closed as soon as it has been read.
            await using var pipe = printed;
            return await receive(pipe, time);
        });
        try
        {
            // The streams of a process cannot be called off, so waiting for them is.
            return (true, await collecting.WaitAsync(time));
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { return (true, null); }
    }

    private static readonly Lock OneStart = new();

    /// <summary>
    /// The started program gets no standard error, as from the implementation in Rust. Unlike there, it is also kept from
    /// holding on to that of this program, which whoever reads it would otherwise never see end: Rust does not take the
    /// inheritance away from its own standard error. Both are set back at once; only a process that another thread starts
    /// in between sees them.
    /// </summary>
    private static void StartWithoutError(Process process)
    {
        const int errorNumber = -12;
        const uint inherit = 1;
        lock (OneStart)
        {
            var mine = GetStdHandle(errorNumber);
            var inherited = mine is not (0 or -1) && GetHandleInformation(mine, out var flags) != 0 && (flags & inherit) != 0;
            if (inherited) _ = SetHandleInformation(mine, inherit, 0);
            _ = SetStdHandle(errorNumber, 0);
            try { process.Start(); }
            finally
            {
                _ = SetStdHandle(errorNumber, mine);
                if (inherited) _ = SetHandleInformation(mine, inherit, inherit);
            }
        }
    }

    /// <summary>FILE_ID_INFO. The 16 bytes of the id are held as two numbers.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileIdInformation
    {
        public ulong Volume, IdFirst, IdLast;
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafePipeHandle CreateFileW(string name, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);
    [LibraryImport("kernel32", SetLastError = true)] private static partial SafeProcessHandle OpenProcess(uint access, int inherit, uint id);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial int QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* path, ref uint length);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileIdInformation information, uint size);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint length, uint flags);
    [LibraryImport("user32")] private static partial int AllowSetForegroundWindow(uint process);
    [LibraryImport("kernel32")] private static partial nint GetStdHandle(int number);
    [LibraryImport("kernel32")] private static partial int SetStdHandle(int number, nint handle);
    [LibraryImport("kernel32")] private static partial int GetHandleInformation(nint handle, out uint flags);
    [LibraryImport("kernel32")] private static partial int SetHandleInformation(nint handle, uint what, uint flags);
}
