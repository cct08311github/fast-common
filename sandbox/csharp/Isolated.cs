using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Fast.Sandbox;

/// <summary>How little the container may reach.</summary>
public enum ContainerKind
{
    /// <summary>Also some system files, common registry keys and COM objects.</summary>
    Ordinary = 0,

    /// <summary>Not even what Windows opens to all containers.</summary>
    Strict = 1,
}

/// <summary>Where a start failed. The numbers are those of Step in start.rs.</summary>
public enum StartStep { Arguments = 1, Container, Job, Pipes, Attributes, Create, CheckJob, CheckContainer, CheckMitigations, Resume }

/// <summary>The program was not started, or was ended before it ran, because one of the limits is missing.</summary>
public sealed class IsolationException(StartStep step, int code) : Win32Exception(code)
{
    public StartStep Step => step;
}

/// <summary>
/// A running program that reads untrusted data with as few rights as Windows allows. It has one pipe to read from and
/// one to write to, and nothing else. Disposing ends it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class Isolated : IDisposable
{
    private readonly SafeWaitHandle _process;
    private readonly SafeFileHandle _job;
    private readonly FileStream _input, _output;

    private Isolated(in Started started)
    {
        _process = new SafeWaitHandle(started.Process, true);
        _job = new SafeFileHandle(started.Job, true);
        _input = new FileStream(new SafeFileHandle(started.Input, true), FileAccess.Write, 0);
        _output = new FileStream(new SafeFileHandle(started.Output, true), FileAccess.Read, 0);
    }

    /// <summary>The exit code, once <see cref="Exchange"/> is over. Null when it had to be ended.</summary>
    public uint? Code { get; private set; }

    /// <param name="program">The full path. It gets no arguments; what to do comes through its input.</param>
    /// <param name="container">Programs with the same name can reach each other, so two that must not get two names.</param>
    /// <param name="memory">The most memory it may use, in bytes.</param>
    public static unsafe Isolated Start(string program, string container, ContainerKind kind, long memory)
    {
        Started started;
        uint step;
        fixed (char* path = program, name = container)
            step = fast_sandbox_start(path, (nuint)program.Length, name, (nuint)container.Length, (uint)kind, (nuint)memory, &started);
        return step == 0 ? new Isolated(started) : throw new IsolationException((StartStep)step, (int)started.Code);
    }

    /// <summary>Deletes the folder and the registry key that Windows has made for a container. No program may run in it.</summary>
    public static unsafe bool Forget(string container)
    {
        fixed (char* name = container) return fast_sandbox_forget(name, (nuint)container.Length) == 0;
    }

    /// <summary>
    /// Sends the input and collects the answer at the same time; one after the other, both programs could wait for each
    /// other for ever. Null when the program fails, takes too long, or answers with more than <paramref name="most"/> bytes.
    /// </summary>
    public async Task<byte[]?> Exchange(ReadOnlyMemory<byte> input, int most, TimeSpan limit, CancellationToken stop = default)
    {
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(limit);
        // Reading and writing a pipe cannot be called off, but both return at once when the program is gone.
        await using var end = clock.Token.Register(End);
        var sending = Task.Run(() => Send(input), CancellationToken.None);
        var answer = await Task.Run(() => Receive(most), CancellationToken.None);
        if (answer is null) End();
        await sending;
        stop.ThrowIfCancellationRequested();
        if (answer is null || clock.IsCancellationRequested) return null;
        Code = await Task.Run(ExitCode, CancellationToken.None);
        return Code == 0 ? answer : null;
    }

    private void End() => _ = TerminateJobObject(_job, 1);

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
    }

    private byte[]? Receive(int most)
    {
        var answer = new MemoryStream();
        var part = new byte[64 * 1024];
        try
        {
            while (_output.Read(part) is > 0 and var count)
            {
                if (answer.Length + count > most) return null;
                answer.Write(part, 0, count);
            }
        }
        catch (IOException) { return null; }
        return answer.ToArray();
    }

    /// <summary>The output is closed, so the program is about to end.</summary>
    private uint? ExitCode()
    {
        const uint patience = 2000;
        return WaitForSingleObject(_process, patience) == 0 && GetExitCodeProcess(_process, out var code) != 0 ? code : null;
    }

    public void Dispose()
    {
        End();
        _input.Dispose();
        _output.Dispose();
        _process.Dispose();
        _job.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Started
    {
        public nint Input, Output, Process, Job;
        public uint Code;
    }

    [LibraryImport("fast_sandbox")]
    private static unsafe partial uint fast_sandbox_start(char* program, nuint programLength, char* container, nuint containerLength, uint strict, nuint memory, Started* started);
    [LibraryImport("fast_sandbox")]
    private static unsafe partial uint fast_sandbox_forget(char* container, nuint containerLength);
    [LibraryImport("kernel32")] private static partial int TerminateJobObject(SafeFileHandle job, uint code);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(SafeWaitHandle handle, uint limit);
    [LibraryImport("kernel32")] private static partial int GetExitCodeProcess(SafeWaitHandle process, out uint code);
}
