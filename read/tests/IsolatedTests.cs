using System.Runtime.Versioning;
using Fast.Sandbox;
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

    [Fact]
    public Task More_than_allowed_has_no_exit_code() => With(async reader =>
    {
        var outcome = await reader.Exchange(Blocks.Input("text\n"u8.ToArray()), 1, Ample);
        Assert.Null(outcome.Code);
        Assert.InRange(outcome.Output.Length, 0, 1);
    });
}
