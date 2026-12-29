using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Fast.Sandbox;

/// <summary>How little the container may reach.</summary>
public enum ContainerKind
{
    /// <summary>Not even what Windows opens to all containers.</summary>
    Strict = 0,

    /// <summary>Also some system files and COM objects, and most of the user's settings in the registry, for reading only.</summary>
    Ordinary = 1,
}

/// <summary>Where a start failed. The numbers are those of Step in start.rs.</summary>
public enum StartStep { Arguments = 1, Container, Job, Pipes, Attributes, Create, CheckJob, CheckContainer, CheckMitigations, Resume, Folder }

/// <summary>The program was not started, or was ended before it ran, because one of the limits is missing.</summary>
public sealed class IsolationException(StartStep step, int code) : Win32Exception(code)
{
    public StartStep Step => step;
}

/// <summary>What came of one document.</summary>
/// <param name="Output">What arrived, also when the program failed. Never more than was allowed.</param>
/// <param name="Code">The exit code. Null when the program took too long, put out more than was allowed, or its output could not be read.</param>
public readonly record struct Outcome(byte[] Output, uint? Code)
{
    /// <summary>The program came to its end by itself. Whether the output is complete is for its format to say.</summary>
    public bool Ended => Code == 0;
}

/// <summary>
/// A running program that reads untrusted data with as few rights as Windows allows. It has one pipe to read from and
/// one to write to, and nothing else. Disposing ends it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class Isolated : IDisposable
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    // The numbers go to Rust, where 0 is the strict kind. Does not compile when they change.
    private const int Numbers = 1 / ((int)ContainerKind.Strict == 0 && (int)ContainerKind.Ordinary == 1 ? 1 : 0);

    // The longest that a timer of .NET takes, less the grace that is added to it.
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1) - Grace;

    private readonly SafeWaitHandle _process;
    private readonly SafeFileHandle _job;
    private readonly FileStream _input, _output;
    // The first Exchange closes the input, so there is nothing that another one could send.
    private int _exchanged;

    private Isolated(in Started started)
    {
        _process = new SafeWaitHandle(started.Process, true);
        _job = new SafeFileHandle(started.Job, true);
        _input = new FileStream(new SafeFileHandle(started.Input, true), FileAccess.Write, 0);
        _output = new FileStream(new SafeFileHandle(started.Output, true), FileAccess.Read, 0);
    }

    /// <param name="program">The full path. It gets no arguments; what to do comes through its input.</param>
    /// <param name="container">The name of the container, with a letter or digit at both ends; case does not matter. One program at a time runs in it for each user; starting a second one fails with ERROR_BUSY (170).</param>
    /// <param name="memory">The most memory it may use, in bytes.</param>
    /// <param name="folder">The folder on this computer with the libraries and data that belong to it. Everything in it can be read from this container from now on. Only a drive that keeps rules about who may read, as NTFS and ReFS do, can be given that right. On FAT32 or exFAT a <see cref="ContainerKind.Strict"/> start with a folder fails at <see cref="StartStep.Folder"/> with ERROR_NOT_SUPPORTED (50), and the user has to put the tool on an NTFS drive. An <see cref="ContainerKind.Ordinary"/> one goes ahead, as its program reads there without the right: also files on that drive that nobody has given it, which is one more reason to use the strict kind. The right is inherited from the folder: a file that is moved in later keeps the rules it had, and what has inheritance switched off has its own, so the program may not be able to read these although the start succeeds. A folder without a list of rules (a NULL DACL) fails at <see cref="StartStep.Folder"/> with ERROR_INVALID_ACL (1336).</param>
    public static unsafe Isolated Start(string program, string container, ContainerKind kind, long memory, string? folder = null)
    {
        // A negative number would become a very large one.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memory);
        Started started;
        uint step;
        fixed (char* path = program, name = container, open = folder)
            step = fast_sandbox_start_2(path, (nuint)program.Length, name, (nuint)container.Length, (uint)kind, (nuint)memory, open, (nuint)(folder?.Length ?? 0), &started);
        return step == 0 ? new Isolated(started) : throw new IsolationException((StartStep)step, (int)started.Code);
    }

    /// <summary>Deletes the folder and the registry key that Windows has made for a container. No program may run in it. The right to read a folder that a start has named stays with that folder.</summary>
    public static unsafe bool Forget(string container)
    {
        fixed (char* name = container) return fast_sandbox_forget(name, (nuint)container.Length) == 0;
    }

    /// <summary>
    /// Sends the input and collects the output at the same time; one after the other, both programs could wait for each
    /// other for ever. The program is ended when it takes too long, puts out more than <paramref name="most"/> bytes or
    /// its output cannot be read, and the outcome has no exit code then, also when the program was already at its end.
    /// It closes the input: a second call of either Exchange fails with <see cref="InvalidOperationException"/>.
    /// </summary>
    public async Task<Outcome> Exchange(ReadOnlyMemory<byte> input, int most, TimeSpan limit, CancellationToken stop = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(most);
        Check(limit);
        Once();
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(limit);
        // Reading and writing a pipe cannot be called off, but both return at once when the program is gone.
        await using var end = clock.Token.Register(End).ConfigureAwait(false);
        var output = new MemoryStream();
        var receiving = Task.Run(() => Receive(output, most), CancellationToken.None);
        var both = Task.WhenAll(Task.Run(() => Send(input), CancellationToken.None), receiving);
        // Not back on the caller's thread: time that it is busy with other things is not the program's.
        if (!await Ended(both, clock.Token).ConfigureAwait(false))
        {
            stop.ThrowIfCancellationRequested();
            return new(Copy(output), null);
        }
        await both.ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        var code = !await receiving.ConfigureAwait(false) ? null : await Task.Run(ExitCode, CancellationToken.None).ConfigureAwait(false);
        // Without an exit code it may still run, with its output closed.
        if (code is null) End();
        stop.ThrowIfCancellationRequested();
        // Asked after the wait: a program that is ended during it has an exit code as well.
        return new(Copy(output), clock.IsCancellationRequested ? null : code);
    }

    /// <summary>
    /// Sends the input while <paramref name="take"/> reads the output, for an output that is too large to be kept. The second
    /// argument gives the exit code, or null when the program still runs, and is to be asked after the end of the output. When
    /// it takes too long the program is ended, so the output stops early, and the result is null whatever was made of it.
    /// Like the other Exchange it works once.
    /// </summary>
    public async Task<T?> Exchange<T>(ReadOnlyMemory<byte> input, Func<Stream, Func<uint?>, T?> take, TimeSpan limit, CancellationToken stop = default) where T : class
    {
        Check(limit);
        Once();
        var sending = Task.Run(() => Send(input), CancellationToken.None);
        try { return await Talk((_, output) => take(output, ExitCode), limit, stop).ConfigureAwait(false); }
        finally
        {
            End();
            // Writing returns when the program is gone; see above for one that Windows cannot end.
            await Task.WhenAny(sending, Task.Delay(Grace, CancellationToken.None)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// For a program that is asked several times: writes to its input and reads from its output, in this order or in turns.
    /// Null when that did not come to an end, in time or at all, or gave null; the program has been ended then. A callback
    /// that fails in time passes its exception on, unless a pipe failed, or ended before the callback had what it read for.
    /// </summary>
    public async Task<T?> Talk<T>(Func<Stream, Stream, T?> talk, TimeSpan limit, CancellationToken stop = default) where T : class
    {
        Check(limit);
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(limit);
        await using var end = clock.Token.Register(End).ConfigureAwait(false);
        var talking = Task.Run(() =>
        {
            var (input, output) = (new Watched(_input), new Watched(_output));
            try
            {
                var made = talk(input, output);
                // Ended for taking too long before this was complete, so it may be cut short.
                return clock.IsCancellationRequested ? null : made;
            }
            // Ended for taking too long or called off, so what failed may only have been cut short.
            catch (Exception) when (clock.IsCancellationRequested) { return null; }
            // It ended.
            catch (IOException e) when (input.Failed || output.Failed || output.Ended && e is EndOfStreamException) { return null; }
        }, CancellationToken.None);
        T? answer = null;
        // Not back on the caller's thread, or the limit could end a program that has answered in time.
        try
        {
            if (await Ended(talking, clock.Token).ConfigureAwait(false)) answer = await talking.ConfigureAwait(false);
        }
        // It was ended in the middle, whatever was made of that.
        catch (Exception) when (stop.IsCancellationRequested) { }
        finally
        {
            if (answer is null) End();
        }
        stop.ThrowIfCancellationRequested();
        return answer;
    }

    /// <summary>Sends the parts of one question and returns its answer, which has its length in front as 32 bits.</summary>
    /// <param name="question">Nothing to wait for what the program says by itself when it is ready.</param>
    public Task<byte[]?> Ask(IReadOnlyList<ReadOnlyMemory<byte>> question, int most, TimeSpan limit, CancellationToken stop = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(most);
        return Talk((input, output) =>
        {
            foreach (var part in question) input.Write(part.Span);
            var head = new byte[4];
            output.ReadExactly(head);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(head);
            if (length > most) return null;
            var answer = new byte[length];
            output.ReadExactly(answer);
            return answer;
        }, limit, stop);
    }

    /// <summary>
    /// Waits for work on the pipes until the clock ends the program, and after that only for <see cref="Grace"/>: even a
    /// program that Windows cannot end does not hold this one. False when the work still goes on then.
    /// </summary>
    internal static async Task<bool> Ended(Task work, CancellationToken clock)
    {
        // Looked at also when nobody waits for it any more, or it would count as a failure that nobody has seen.
        _ = work.ContinueWith(failed => failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        if (await Task.WhenAny(work, Task.Delay(Timeout.InfiniteTimeSpan, clock)).ConfigureAwait(false) != work)
            await Task.WhenAny(work, Task.Delay(Grace, CancellationToken.None)).ConfigureAwait(false);
        return work.IsCompleted;
    }

    private void Once()
    {
        ObjectDisposedException.ThrowIf(_job is { IsClosed: true }, this);
        // A callback of Talk may have closed the input, and then nothing could be sent either.
        if (Interlocked.Exchange(ref _exchanged, 1) != 0 || _input is { CanWrite: false })
            throw new InvalidOperationException("The input has been sent or closed already.");
    }

    /// <summary>A time that the timers cannot take would be read as another one, or as no limit at all.</summary>
    private static void Check(TimeSpan limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, Longest);
    }

    /// <summary>Nothing may be added while it is copied.</summary>
    private static byte[] Copy(MemoryStream output)
    {
        lock (output) return output.ToArray();
    }

    private void End()
    {
        // A timer can come after another thread has disposed of this, and nobody could catch what it throws there.
        try { _ = TerminateJobObject(_job, 1); }
        catch (ObjectDisposedException) { }
    }

    private void Send(ReadOnlyMemory<byte> input)
    {
        try
        {
            using (_input) _input.Write(input.Span);
        }
        catch (IOException)
        {
            // The program ended before it had read everything. Its exit code says whether that is a failure.
        }
        // Disposed of after the time was up, while this still waited to run. Nobody may be left to see what it throws.
        catch (ObjectDisposedException) { }
    }

    /// <summary>False when not all of the output was taken: there was more than <paramref name="most"/>, or reading failed.</summary>
    private bool Receive(MemoryStream output, int most)
    {
        var part = new byte[64 * 1024];
        try
        {
            while (_output.Read(part) is > 0 and var count)
            {
                if (output.Length + count > most)
                {
                    End();
                    return false;
                }
                lock (output) output.Write(part, 0, count);
            }
        }
        catch (IOException)
        {
            End();
            return false;
        }
        return true;
    }

    /// <summary>The output is closed, so the program is about to end.</summary>
    private uint? ExitCode()
    {
        return WaitForSingleObject(_process, (uint)Grace.TotalMilliseconds) == 0 && GetExitCodeProcess(_process, out var code) != 0 ? code : null;
    }

    public void Dispose()
    {
        // A closed handle cannot be asked to end anything.
        if (_job.IsClosed) return;
        End();
        _input.Dispose();
        _output.Dispose();
        _process.Dispose();
        _job.Dispose();
    }

    /// <summary>A pipe as the callback gets it. It notes its own end, which tells that from what else goes wrong there.</summary>
    private sealed class Watched(Stream pipe) : Stream
    {
        /// <summary>Reading came to the end.</summary>
        public bool Ended { get; private set; }

        /// <summary>Reading or writing failed.</summary>
        public bool Failed { get; private set; }

        public override bool CanRead => pipe.CanRead;
        public override bool CanWrite => pipe.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            try
            {
                var count = pipe.Read(buffer);
                Ended |= count == 0 && !buffer.IsEmpty;
                return count;
            }
            catch (IOException) { Failed = true; throw; }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try { pipe.Write(buffer); }
            catch (IOException) { Failed = true; throw; }
        }

        public override void Flush()
        {
            try { pipe.Flush(); }
            catch (IOException) { Failed = true; throw; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) pipe.Dispose();
            base.Dispose(disposing);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Started
    {
        public nint Input, Output, Process, Job;
        public uint Code;
    }

    // "_2": the numbers of the kinds changed their meaning, so a caller or a library from before has to fail to start.
    [LibraryImport("fast_sandbox")]
    private static unsafe partial uint fast_sandbox_start_2(char* program, nuint programLength, char* container, nuint containerLength, uint kind, nuint memory, char* folder, nuint folderLength, Started* started);
    [LibraryImport("fast_sandbox")]
    private static unsafe partial uint fast_sandbox_forget(char* container, nuint containerLength);
    [LibraryImport("kernel32"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int TerminateJobObject(SafeFileHandle job, uint code);
    [LibraryImport("kernel32"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial uint WaitForSingleObject(SafeWaitHandle handle, uint limit);
    [LibraryImport("kernel32"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int GetExitCodeProcess(SafeWaitHandle process, out uint code);
}
