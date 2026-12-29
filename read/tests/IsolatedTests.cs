using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Fast.Sandbox;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Fast.Read.Tests;

/// <summary>
/// When <see cref="Isolated"/> gives an answer and when not, with the real reader in its container. What is needed is as
/// for <see cref="ContainerTests"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class IsolatedTests
{
    private const string Name = "Fast.Test.Read.Isolated";

    // Far more than any of these needs, so that a slow computer does not change what is seen.
    private static readonly TimeSpan Ample = TimeSpan.FromSeconds(30);

    private static async Task With(Func<Isolated, Task> test)
    {
        var program = Environment.GetEnvironmentVariable("FAST_READER");
        Assert.SkipWhen(program is null, "Needs Windows and FAST_READER.");
        try
        {
            using var reader = Isolated.Start(Path.GetFullPath(program), Name, ContainerKind.Strict, 1L << 30);
            await test(reader);
        }
        finally { Isolated.Forget(Name); }
    }

    /// <summary>The output of a reader that waits for its input ends only when the time is up and it is ended.</summary>
    [Fact]
    public Task What_is_made_after_the_time_is_up_is_not_an_answer() => With(async reader =>
        Assert.Null(await reader.Talk((_, output) =>
        {
            output.CopyTo(Stream.Null);
            return "late";
        }, TimeSpan.FromSeconds(3))));

    [Fact]
    public Task An_exception_of_the_callback_comes_through() => With(async reader =>
    {
        var thrown = await Assert.ThrowsAsync<IOException>(() => reader.Talk<string>((_, _) => throw new IOException("mine"), Ample));
        Assert.Equal("mine", thrown.Message);
    });

    [Fact]
    public Task A_timeout_of_the_callback_in_time_comes_through() => With(async reader =>
        await Assert.ThrowsAsync<TimeoutException>(() => reader.Talk<string>((_, _) => throw new TimeoutException(), Ample)));

    [Fact]
    public Task An_exception_of_the_callback_after_the_output_has_ended_comes_through() => With(async reader =>
    {
        var thrown = await Assert.ThrowsAsync<IOException>(() => reader.Talk<string>((input, output) =>
        {
            input.Dispose();
            output.CopyTo(Stream.Null);
            throw new IOException("mine");
        }, Ample));
        Assert.Equal("mine", thrown.Message);
    });

    /// <summary>As a callback does that reads an answer which was cut off when the program was ended.</summary>
    [Fact]
    public Task What_fails_after_the_time_is_up_gives_nothing() => With(async reader =>
        Assert.Null(await reader.Talk<string>((_, output) =>
        {
            output.CopyTo(Stream.Null);
            throw new InvalidDataException();
        }, TimeSpan.FromSeconds(3))));

    [Fact]
    public Task Disposing_while_it_talks_leaves_calling_off_working() => With(async reader =>
    {
        using var release = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var talking = new TaskCompletionSource();
        var talk = reader.Talk((_, _) =>
        {
            talking.SetResult();
            return release.Wait(Ample) ? "made" : null;
        }, Ample, stop.Token);
        await talking.Task.WaitAsync(Ample);
        reader.Dispose();
        // This runs what the timer runs, but here an exception is seen.
        stop.Cancel();
        release.Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => talk);
    });

    /// <summary>The output is swapped for a pipe that stays open, as when another process holds a copy of it.</summary>
    [Fact]
    public Task Calling_off_counts_also_when_the_output_does_not_close() => With(async reader =>
    {
        using var held = new AnonymousPipeServerStream(PipeDirection.In);
        var field = typeof(Isolated).GetField("_output", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using var real = (FileStream)field.GetValue(reader)!;
        // The stream owns the reading end from here on, so it stays open for as long as something reads from it.
        var reading = new SafeFileHandle(held.SafePipeHandle.DangerousGetHandle(), true);
        held.SafePipeHandle.SetHandleAsInvalid();
        field.SetValue(reader, new FileStream(reading, FileAccess.Read, 0));
        using var stop = new CancellationTokenSource();
        // Far longer than this test waits: it is the calling off that ends the wait, not the limit.
        var exchange = reader.Exchange(ReadOnlyMemory<byte>.Empty, 1024, TimeSpan.FromMinutes(10), stop.Token);
        stop.Cancel();
        try { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exchange.WaitAsync(Ample)); }
        // The reading that still waits comes to its end.
        finally { held.DisposeLocalCopyOfClientHandle(); }
    });

    /// <summary>Needs no program, so it runs everywhere.</summary>
    [Fact]
    public async Task Work_that_does_not_end_is_left_soon_after_calling_off()
    {
        var never = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        var waiting = Isolated.Ended(never.Task, stop.Token);
        stop.Cancel();
        Assert.False(await waiting.WaitAsync(Ample));
        Assert.True(await Isolated.Ended(Task.CompletedTask, stop.Token));
        Assert.True(await Isolated.Ended(Task.FromException(new TimeoutException()), CancellationToken.None));
    }

    [Fact]
    public Task Reading_past_the_end_of_the_program_gives_nothing() => With(async reader =>
        Assert.Null(await reader.Talk((input, output) =>
        {
            // Without input, the reader ends.
            input.Dispose();
            output.CopyTo(Stream.Null);
            output.ReadExactly(new byte[1]);
            return "more";
        }, Ample)));

    [Fact]
    public Task An_answer_does_not_wait_for_the_thread_of_the_caller() => With(async reader =>
    {
        using var asked = new ManualResetEventSlim();
        var before = SynchronizationContext.Current;
        Task<string?> answer;
        SynchronizationContext.SetSynchronizationContext(new Busy());
        try
        {
            // Not complete before it is awaited, so that there is something to come back from.
            answer = reader.Talk((_, _) => asked.Wait(Ample) ? "made" : null, Ample);
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
        asked.Set();
        Assert.Equal("made", await answer.WaitAsync(Ample));
    });

    /// <summary>A thread that never gets to what is left for it.</summary>
    private sealed class Busy : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) { }
    }

    [Fact]
    public Task Disposing_again_does_nothing() => With(reader =>
    {
        reader.Dispose();
        reader.Dispose();
        return Task.CompletedTask;
    });

    /// <summary>A program that closes its output and goes on. Pipes of this side stand in, so that the reader does just that.</summary>
    [Fact]
    public Task A_program_that_runs_on_after_its_output_is_ended() => With(async reader =>
    {
        FieldInfo Pipe(string name) => typeof(Isolated).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        // Kept open, so the reader goes on waiting for its input.
        using var input = (FileStream)Pipe("_input").GetValue(reader)!;
        using var output = (FileStream)Pipe("_output").GetValue(reader)!;
        using var unread = new AnonymousPipeServerStream(PipeDirection.In);
        var writing = new SafeFileHandle(unread.ClientSafePipeHandle.DangerousGetHandle(), true);
        unread.ClientSafePipeHandle.SetHandleAsInvalid();
        Pipe("_input").SetValue(reader, new FileStream(writing, FileAccess.Write, 0));
        var ended = new AnonymousPipeServerStream(PipeDirection.In);
        ended.DisposeLocalCopyOfClientHandle();
        var reading = new SafeFileHandle(ended.SafePipeHandle.DangerousGetHandle(), true);
        ended.SafePipeHandle.SetHandleAsInvalid();
        Pipe("_output").SetValue(reader, new FileStream(reading, FileAccess.Read, 0));
        var outcome = await reader.Exchange(ReadOnlyMemory<byte>.Empty, 1024, Ample);
        Assert.Null(outcome.Code);
        // The output of the reader itself ends only when it is gone.
        await output.CopyToAsync(Stream.Null).WaitAsync(Ample);
    });

    /// <summary>Needs no program: the first call fails for the lack of one, and the second before it gets that far.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_second_Exchange_fails(bool firstTaken, bool secondTaken)
    {
        var reader = (Isolated)RuntimeHelpers.GetUninitializedObject(typeof(Isolated));
        Task Exchange(bool taken) => taken
            ? reader.Exchange<string>(ReadOnlyMemory<byte>.Empty, (_, _) => throw new IOException(), Ample)
            : reader.Exchange(ReadOnlyMemory<byte>.Empty, 1024, Ample);
        var first = await Record.ExceptionAsync(() => Exchange(firstTaken));
        Assert.IsNotType<InvalidOperationException>(first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Exchange(secondTaken));
    }

    /// <summary>Needs no program. A callback of Talk can close the input, as is done here by hand.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Exchange_after_the_input_was_closed_fails(bool taken)
    {
        var reader = (Isolated)RuntimeHelpers.GetUninitializedObject(typeof(Isolated));
        var input = new FileStream(Path.Combine(AppContext.BaseDirectory, "closed-" + Path.GetRandomFileName()), FileMode.Create,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        input.Dispose();
        typeof(Isolated).GetField("_input", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(reader, input);
        await Assert.ThrowsAsync<InvalidOperationException>(() => taken
            ? reader.Exchange<string>(ReadOnlyMemory<byte>.Empty, (_, _) => null, Ample)
            : reader.Exchange(ReadOnlyMemory<byte>.Empty, 1024, Ample));
    }

    [Fact]
    public Task A_negative_amount_is_refused() => With(async reader =>
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.Exchange(ReadOnlyMemory<byte>.Empty, -1, Ample));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.Ask([], -1, Ample));
    });

    /// <summary>Sending runs beside the generic Exchange, and can come to run only after it has given up and all is disposed of.</summary>
    [Fact]
    public Task Sending_after_disposing_throws_nothing() => With(reader =>
    {
        reader.Dispose();
        var send = typeof(Isolated).GetMethod("Send", BindingFlags.NonPublic | BindingFlags.Instance)!;
        send.Invoke(reader, [(ReadOnlyMemory<byte>)new byte[1]]);
        return Task.CompletedTask;
    });

    [Fact]
    public Task More_than_allowed_has_no_exit_code() => With(async reader =>
    {
        var outcome = await reader.Exchange(Blocks.Input("text\n"u8.ToArray()), 1, Ample);
        Assert.Null(outcome.Code);
        Assert.InRange(outcome.Output.Length, 0, 1);
    });
}
