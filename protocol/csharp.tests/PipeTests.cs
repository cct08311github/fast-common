using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using Xunit;
using FileIdInformation = Fast.Protocol.PipeClient.FileIdInformation;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Fast.Protocol.Tests;

/// <summary>
/// The pipe on Windows, also with the implementation in Rust at the other end. The tests of one class run one after
/// another, so a name of a program can be used again. Not tried, as it needs a second account or raised rights: a program
/// raised by User Account Control, and a caller of another integrity level.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PipeTests
{
    private sealed class Echo : IReceiver
    {
        /// <summary>How many requests have reached <see cref="Take"/>.</summary>
        public int Taken;

        public bool Offers(string action) => action is "word" or "status" or "batch";

        public ValueTask<Answer> Take(Request request, int caller)
        {
            Interlocked.Increment(ref Taken);
            return Respond(request, caller);
        }

        private static ValueTask<Answer> Respond(Request request, int caller) => request.Action switch
        {
            // More than the buffer of a pipe holds, for a caller that does not read.
            _ when request.Id == "big" => new(new Answer(Code.Taken, Result: new JsonObject { ["a"] = new string('x', 200_000) })),
            WordAction word => new(new Answer(Code.Taken, Result: new JsonObject { ["path"] = word.Files[0].Path, ["id"] = request.Id, ["caller"] = caller })),
            BatchAction => throw new NotSupportedException(),
            _ => new(new Answer(Code.Busy)),
        };
    }

    private static readonly string ThisFile = Environment.ProcessPath!;
    private static readonly FileRef[] Files = [new(@"C:\報告\一.pdf")];
    private static readonly Request Word = new("r1", new WordAction(Files));

    private static async Task Works(FastProgram program)
    {
        var (delivery, answer) = await PipeClient.Ask(program, ThisFile, Word);
        Assert.Equal((Delivery.Answered, Code.Taken), (delivery, answer!.Code));
        Assert.Equal(Files[0].Path, answer.Result!["path"]!.GetValue<string>());
        Assert.Equal(Word.Id, answer.Result["id"]!.GetValue<string>());
        Assert.Equal(Environment.ProcessId, answer.Result["caller"]!.GetValue<int>());
    }

    /// <summary>A caller of our own making.</summary>
    private static NamedPipeClientStream Connect(FastProgram program, TokenImpersonationLevel level = TokenImpersonationLevel.Identification)
    {
        var pipe = new NamedPipeClientStream(".", Identity.OfThisProgram().PipeOf(program), PipeDirection.InOut, PipeOptions.Asynchronous, level);
        pipe.Connect(3000);
        return pipe;
    }

    private static void OnlyOnWindows() => Assert.SkipUnless(OperatingSystem.IsWindows(), "The pipe is a part of Windows.");

    [Fact]
    public void FileInformationMatchesWindows()
    {
        // FILE_ID_INFO is a 64-bit volume serial number and an id of 16 bytes.
        static int Offset(string field) => Marshal.OffsetOf<FileIdInformation>(field).ToInt32();
        Assert.Equal((24, 0, 8, 16), (Marshal.SizeOf<FileIdInformation>(), Offset(nameof(FileIdInformation.Volume)),
            Offset(nameof(FileIdInformation.IdFirst)), Offset(nameof(FileIdInformation.IdLast))));
    }

    [Fact]
    public void KnownIdentitiesDecideAndElseTheFinalPaths()
    {
        static PipeClient.Seen Seen((ulong Volume, ulong First, ulong Last)? id, string? path) =>
            new(id is { } x ? new FileIdInformation { Volume = x.Volume, IdFirst = x.First, IdLast = x.Last } : null, path);
        (ulong, ulong, ulong)? one = (1, 2, 0);
        Assert.True(PipeClient.IsSameFile(Seen(one, @"C:\a"), Seen(one, @"D:\b")));
        Assert.True(PipeClient.IsSameFile(Seen(one, null), Seen(one, null)));
        foreach (var other in new (ulong, ulong, ulong)?[] { (3, 2, 0), (1, 3, 0), (1, 2, 3) })
            Assert.False(PipeClient.IsSameFile(Seen(one, @"C:\a"), Seen(other, @"C:\a")));
        foreach (var unknown in new (ulong, ulong, ulong)?[]
            { null, (0, 2, 0), (ulong.MaxValue, 2, 0), (1, 0, 0), (1, ulong.MaxValue, ulong.MaxValue) })
        {
            PipeClient.Seen At(string? path) => Seen(unknown, path);
            Assert.True(PipeClient.IsSameFile(At(@"\\?\E:\Tools\報告.exe"), At(@"\\?\e:\TOOLS\報告.EXE")));
            Assert.True(PipeClient.IsSameFile(Seen(one, @"C:\a"), At(@"C:\a")));
            Assert.True(PipeClient.IsSameFile(At(@"C:\a"), Seen(one, @"C:\a")));
            Assert.False(PipeClient.IsSameFile(At(@"C:\a"), At(@"C:\b")));
            Assert.False(PipeClient.IsSameFile(At(@"C:\é"), At(@"C:\É")));
            Assert.False(PipeClient.IsSameFile(At(@"C:\a"), At(null)));
            Assert.False(PipeClient.IsSameFile(At(null), At(null)));
        }
    }

    [Fact]
    public async Task NothingIsSentWhenWindowsDoesNotSayWhoAsks()
    {
        static Identity Refused() => throw new System.Security.SecurityException();
        var text = Word.ToText().Text!;
        var passed = await PipeClient.PassOn(FastProgram.FastPdf, ThisFile, text, Word.Id, PipeClient.Exchange, PipeClient.Exchange, Refused);
        Assert.Equal(new Reply(Delivery.NotSent), passed);
        Assert.Equal(new Reply(Delivery.NotSent), await PipeClient.StartWith(ThisFile, Word, Refused));
    }

    [Fact]
    public void AStandardInputThatCannotBeTakenEndsWithTwo()
    {
        var read = StandardRequest.Read(FastProgram.FastPdf, _ => true, _ => throw new System.ComponentModel.Win32Exception(6));
        Assert.Equal((null, 2), read);
    }

    [Fact]
    public void AStandardHandleThatIsNotOneEndsWithTwo()
    {
        OnlyOnWindows();
        // Asking for a reader reads nothing.
        var (reader, writer) = (Console.In, Console.Out);
        try { Assert.Equal((null, 2), StandardRequest.Read(FastProgram.FastPdf, _ => true, number => number == -10 ? 0x7ffffff0 : 0x7ffffff4)); }
        finally
        {
            Console.SetIn(reader);
            Console.SetOut(writer);
        }
    }

    /// <summary>Files stand in for the handles: they are no pipe, so nothing is read after they were taken.</summary>
    [Theory]
    // Which of two files is standard input, output and error.
    [InlineData(0, 1, 1, true)]
    [InlineData(0, 1, 0, true)]
    [InlineData(0, 0, 0, true)]
    [InlineData(0, 1, 2, false)]
    public void AStandardErrorThatIsOneOfTheTwoIsLeft(int input, int output, int error, bool left)
    {
        OnlyOnWindows();
        const int errorNumber = -12;
        // StandardRequest closes those that it takes.
        var files = Enumerable.Range(0, 3).Select(i =>
        {
            var file = File.OpenHandle(ThisFile);
            var handle = file.DangerousGetHandle();
            file.SetHandleAsInvalid();
            return handle;
        }).ToArray();
        var (mine, writer, said) = (GetStdHandle(errorNumber), Console.Error, new StringWriter());
        // Standard input and output are left in every case, as they are closed later.
        var (printer, printed) = (Console.Out, new StringWriter());
        var reader = Console.In;
        try
        {
            Console.SetError(said);
            Console.SetOut(printed);
            Console.SetIn(new StringReader("x"));
            Assert.NotEqual(0, SetStdHandle(errorNumber, files[error]));
            Assert.Equal((null, 2), StandardRequest.Read(FastProgram.FastPdf, _ => true, number => files[number == -10 ? input : output]));
            Assert.Equal(left ? 0 : files[error], GetStdHandle(errorNumber));
            Console.Error.Write("x");
            Assert.Equal(left ? "" : "x", said.ToString());
            Console.Out.Write("x");
            Assert.Equal("", printed.ToString());
            Assert.Equal(-1, Console.In.Read());
        }
        finally
        {
            _ = SetStdHandle(errorNumber, mine);
            Console.SetError(writer);
            Console.SetOut(printer);
            Console.SetIn(reader);
            foreach (var i in Enumerable.Range(0, 3).Except([input, output])) new SafeFileHandle(files[i], true).Dispose();
        }
    }

    [Fact]
    public async Task ATimeThatIsUpBeforeTheFirstByteSendsNothing()
    {
        OnlyOnWindows();
        await using var place = PipeServer.MakePlace(Identity.OfThisProgram(), FastProgram.FastNotes, first: true);
        var late = await PipeClient.PassOn(FastProgram.FastNotes, ThisFile, Word.ToText().Text!, Word.Id, TimeSpan.Zero, PipeClient.Exchange);
        Assert.Equal(new Reply(Delivery.NotSent), late);
    }

    [Fact]
    public async Task TheFileCountsNotThePathItIsFoundBy()
    {
        OnlyOnWindows();
        using var server = new PipeServer(FastProgram.FastRemote, new Echo());
        var link = Path.Combine(Path.GetDirectoryName(ThisFile)!, Path.GetRandomFileName() + ".exe");
        Assert.NotEqual(0, CreateHardLinkW(link, ThisFile, 0));
        try { Assert.Equal(Delivery.Answered, (await PipeClient.Ask(FastProgram.FastRemote, link, Word)).Delivery); }
        finally
        {
            try { File.Delete(link); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int CreateHardLinkW(string name, string existing, nint security);

    [Fact]
    public async Task StartingAndStoppingAtAwkwardMoments()
    {
        OnlyOnWindows();
        var stop = TestContext.Current.CancellationToken;
        // Two that start at the same time: one gets the name.
        for (var i = 0; i < 20; i++)
        {
            using var gate = new Barrier(2);
            PipeServer? Start()
            {
                gate.SignalAndWait(stop);
                try { return new PipeServer(FastProgram.FastVault, new Echo()); }
                catch (System.ComponentModel.Win32Exception) { return null; }
            }
            var both = await Task.WhenAll(Task.Run(Start, stop), Task.Run(Start, stop));
            using var first = both[0];
            using var second = both[1];
            Assert.Single(both, server => server is not null);
        }

        // Stopped while a request is still coming in, and while an answer is not being read: the places close at once.
        var text = (Word with { Id = "big" }).ToText().Text!;
        byte[] whole = [.. BitConverter.GetBytes(text.Length), .. text];
        foreach (var length in new[] { 5, whole.Length })
        {
            var receiver = new Echo();
            var server = new PipeServer(FastProgram.FastVault, receiver);
            await using var pipe = Connect(FastProgram.FastVault);
            await pipe.WriteAsync(whole.AsMemory(0, length), stop);
            if (length == whole.Length)
            {
                // A slow computer may take a while to hand it on. The answer then needs a moment to fill the pipe.
                var waited = Stopwatch.StartNew();
                while (Volatile.Read(ref receiver.Taken) == 0 && waited.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10, stop);
            }
            await Task.Delay(200, stop);
            Assert.Equal(length == whole.Length ? 1 : 0, receiver.Taken);
            var clock = Stopwatch.StartNew();
            server.Dispose();
            Assert.InRange(clock.ElapsedMilliseconds, 0, 999);
        }
    }

    [Fact]
    public async Task ACopyIsNotTheProgramThatAnswered()
    {
        OnlyOnWindows();
        using var server = new PipeServer(FastProgram.FastRemote, new Echo());
        var copy = Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName());
        File.Copy(ThisFile, copy);
        try
        {
            Assert.Equal(Delivery.NotAllowed, (await PipeClient.Ask(FastProgram.FastRemote, copy, Word)).Delivery);
            await Works(FastProgram.FastRemote);
        }
        finally { File.Delete(copy); }
    }

    [Fact]
    public async Task ARequestArrivesAndIsAnswered()
    {
        OnlyOnWindows();
        using (new PipeServer(FastProgram.FastEdit, new Echo()))
        {
            for (var i = 0; i < 20; i++) await Works(FastProgram.FastEdit);
            await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Works(FastProgram.FastEdit)));
            // The name is taken, and another program file is not meant.
            // Access denied: the name has its first owner.
            Assert.Equal(5, Assert.Throws<System.ComponentModel.Win32Exception>(() => new PipeServer(FastProgram.FastEdit, new Echo())).NativeErrorCode);
            Assert.Equal(Delivery.NotAllowed, (await PipeClient.Ask(FastProgram.FastEdit, @"C:\Windows\System32\notepad.exe", Word)).Delivery);
        }
        Assert.Equal(Delivery.NotRunning, (await PipeClient.Ask(FastProgram.FastEdit, ThisFile, Word)).Delivery);
    }

    [Fact]
    public async Task BadCallersHarmNobodyElse()
    {
        OnlyOnWindows();
        var receiver = new Echo();
        using var server = new PipeServer(FastProgram.FastFiles, receiver);
        var stop = TestContext.Current.CancellationToken;

        // Cut off in the middle.
        await using (var pipe = Connect(FastProgram.FastFiles)) await pipe.WriteAsync(new byte[] { 100, 0, 0, 0, (byte)'{' }, stop);
        // More than allowed.
        await using (var pipe = Connect(FastProgram.FastFiles))
        {
            await pipe.WriteAsync(new byte[] { 255, 255, 255, 255 }, stop);
            Assert.Equal(Code.TooLarge, Answer.Read(await pipe.Receive(Format.Most, stop).WaitAsync(TimeSpan.FromSeconds(10), stop), "")!.Code);
        }
        // Does not say who it is.
        await using (var pipe = Connect(FastProgram.FastFiles, TokenImpersonationLevel.Anonymous))
        {
            // In one write: it is turned away as soon as the length is there.
            var text = Word.ToText().Text!;
            await pipe.WriteAsync((byte[])[.. BitConverter.GetBytes(text.Length), .. text], stop);
            await Assert.ThrowsAnyAsync<IOException>(() => pipe.Receive(Format.Most, stop).WaitAsync(TimeSpan.FromSeconds(10), stop));
        }
        Assert.Equal(0, receiver.Taken);
        // There and gone again without a word, more often than there are places.
        for (var i = 0; i < 8; i++) Connect(FastProgram.FastFiles).Dispose();
        await Works(FastProgram.FastFiles);
        // An action that fails inside the program.
        for (var i = 0; i < 6; i++)
            Assert.Equal(Delivery.NoAnswer, (await PipeClient.Ask(FastProgram.FastFiles, ThisFile, new(new BatchAction(Files)))).Delivery);
        await Works(FastProgram.FastFiles);

        // All places taken by callers that say nothing: they are sent away after five seconds.
        var silent = Enumerable.Range(0, 4).Select(_ => Connect(FastProgram.FastFiles)).ToList();
        await Task.Delay(5500, stop);
        await Works(FastProgram.FastFiles);
        silent.ForEach(p => p.Dispose());
    }

    [Fact]
    public async Task ACallerOfAnotherLevelIsRefusedOnItsLength()
    {
        OnlyOnWindows();
        var me = Identity.OfThisProgram();
        var test = TestContext.Current.CancellationToken;
        using var stop = new CancellationTokenSource();
        var receiver = new Echo();
        var serving = PipeServer.Serve(PipeServer.MakePlace(me, FastProgram.FastHub, first: true), me.Integrity + 1, receiver, stop.Token);
        try
        {
            await using var pipe = Connect(FastProgram.FastHub);
            await pipe.WriteAsync(BitConverter.GetBytes(1000), test);
            // The text that the length announces never comes, and the end is there before the exchange would run out of time.
            await Assert.ThrowsAnyAsync<IOException>(() => pipe.Receive(Format.Most, test).WaitAsync(TimeSpan.FromSeconds(2), test));
            Assert.Equal(0, receiver.Taken);
        }
        finally
        {
            await stop.CancelAsync();
            await serving.WaitAsync(TimeSpan.FromSeconds(10), test);
        }
    }

    [Fact]
    public async Task AnIdleReceiverStopsAtOnce()
    {
        OnlyOnWindows();
        var quickest = TimeSpan.MaxValue;
        // The quickest of several, so that a busy computer does not decide.
        for (var i = 0; i < 10; i++)
        {
            var server = new PipeServer(FastProgram.FastHub, new Echo());
            // All places are waiting by now.
            await Task.Delay(100, TestContext.Current.CancellationToken);
            var clock = Stopwatch.StartNew();
            server.Dispose();
            if (clock.Elapsed < quickest) quickest = clock.Elapsed;
        }
        Assert.True(quickest < TimeSpan.FromMilliseconds(40), $"{quickest}");
    }

    [Fact]
    public async Task ACallerGoneBeforeTheListeningBeginsDoesNotUseUpThePlace()
    {
        OnlyOnWindows();
        var me = Identity.OfThisProgram();
        // Windows lets callers in as soon as the place exists.
        var place = PipeServer.MakePlace(me, FastProgram.FastHub, first: true);
        Connect(FastProgram.FastHub).Dispose();
        using var stop = new CancellationTokenSource();
        var serving = PipeServer.Serve(place, me.Integrity, new Echo(), stop.Token);
        try { for (var i = 0; i < 3; i++) await Works(FastProgram.FastHub); }
        finally
        {
            await stop.CancelAsync();
            await serving.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task AReceiverThatSaysNothingDoesNotHoldTheCaller()
    {
        OnlyOnWindows();
        await using var place = PipeServer.MakePlace(Identity.OfThisProgram(), FastProgram.FastNotes, first: true);
        var clock = Stopwatch.StartNew();
        Assert.Equal(Delivery.NoAnswer, (await PipeClient.Ask(FastProgram.FastNotes, ThisFile, new(new StatusAction(Files)))).Delivery);
        Assert.InRange(clock.ElapsedMilliseconds, 900, 3000);
    }

    [Theory]
    [InlineData("FAST_PEER_CSHARP", FastProgram.FastPdf)]
    [InlineData("FAST_PEER_RUST", FastProgram.FastVault)]
    public async Task AProgramIsStartedOnceAndThenAsked(string variable, FastProgram program)
    {
        OnlyOnWindows();
        var file = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(file is null, $"{variable} names the program to start.");
        static (string Way, string Id) Came(Reply reply)
        {
            Assert.Equal((Delivery.Answered, Code.Taken), (reply.Delivery, reply.Answer!.Code));
            return (reply.Answer.Result!["way"]!.GetValue<string>(), reply.Answer.Result["id"]!.GetValue<string>());
        }
        Assert.Equal(["word", "status"], await PipeClient.CapabilitiesOf(program, file));
        Assert.Null(await PipeClient.CapabilitiesOf(FastProgram.FastHub, file));
        // A raised program, and one that cannot tell, does not start it.
        Assert.Null(await PipeClient.CapabilitiesOf(program, file, () => Identity.OfThisProgram() with { Raised = true }));
        Assert.Null(await PipeClient.CapabilitiesOf(program, file, () => throw new System.ComponentModel.Win32Exception()));
        // Here, because only one test at a time can have the program as the window.
        await AnAnswerThatIsNotReadDoesNotKeepTheProgram(program, file);
        // The program that becomes the window is not a process of this test. It ends on the request "end".
        var ending = Word with { Id = "end" };
        try
        {
            // The answer is complete while the program goes on.
            Assert.Equal(("start", "start-1"), Came(await PipeClient.StartWith(file, Word with { Id = "start-1" })));
            // The second process waits for `status` no longer than any caller does; the open one answers after 3 s.
            Assert.Equal(new Reply(Delivery.NoAnswer), await PipeClient.StartWith(file, new(new StatusAction(Files))));
            // A program that ended with nothing to say would look the same, so what the second process prints is looked at.
            await TheSecondProcessSaysThatThereWasNoAnswer(file);
            var asked = await PipeClient.Ask(program, file, Word with { Id = "pipe-2" });
            Assert.Equal(("pipe", "pipe-2"), Came(asked));
            Assert.Equal(Environment.ProcessId, asked.Answer!.Result!["caller"]!.GetValue<int>());
            if (variable == "FAST_PEER_CSHARP" && RustPeer is not null) await ACallerInRustIsKnown(file, RustPeer);
            // Started again although it is open: the second process passes the request on.
            Assert.Equal(("pipe", "again-3"), Came(await PipeClient.StartWith(file, Word with { Id = "again-3" })));
            // A copy does not take the open program for its own, so nothing is sent. It needs the files beside the program.
            var copy = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName() + ".exe");
            File.Copy(file, copy);
            try { Assert.Equal(Code.Busy, (await PipeClient.StartWith(copy, Word)).Answer!.Code); }
            finally
            {
                // It may still be ending.
                try { File.Delete(copy); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Assert.Equal(Code.Action, (await PipeClient.StartWith(file, new(new FindAction()))).Answer!.Code);
            // Standard input must be a pipe.
            using var other = Process.Start(new ProcessStartInfo(file, "--request") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })!;
            try
            {
                await other.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.Equal(2, other.ExitCode);
            }
            finally { if (!other.HasExited) other.Kill(); }
            // It is gone before the test ends, so that a run or build right after does not meet it.
            Assert.Equal(("pipe", "end"), Came(await PipeClient.Ask(program, file, ending)));
            var waited = Stopwatch.StartNew();
            while ((await PipeClient.Ask(program, file, Word)).Delivery != Delivery.NotRunning)
            {
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "It does not end.");
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }
        finally { _ = await PipeClient.Ask(program, file, ending); }
        // Said last, so that everything else is tried without it.
        Assert.SkipWhen(variable == "FAST_PEER_CSHARP" && RustPeer is null, "All tried but a caller in Rust: FAST_PEER_RUST names it.");
    }

    private static string? RustPeer => Environment.GetEnvironmentVariable("FAST_PEER_RUST");

    [Theory]
    [InlineData("FAST_PEER_CSHARP")]
    [InlineData("FAST_PEER_RUST")]
    public async Task LockIsNotTakenWhileAnotherOneRuns(string variable)
    {
        OnlyOnWindows();
        var file = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(file is null, $"{variable} names the program to start.");
        var stop = TestContext.Current.CancellationToken;
        // A name of its own, so that no other test counts. It needs the files beside the program.
        var copy = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName() + ".exe");
        File.Copy(file, copy);
        var locking = new Request("l1", new LockAction());
        try
        {
            // It has no pipe, as one raised by User Account Control has none.
            using (var other = Process.Start(new ProcessStartInfo(copy, "--wait") { RedirectStandardInput = true })!)
            {
                try { Assert.Equal(Code.Busy, (await PipeClient.StartWith(copy, locking)).Answer!.Code); }
                finally
                {
                    other.Kill();
                    await other.WaitForExitAsync(stop);
                }
            }
            // The one that has answered may still be ending.
            var waited = Stopwatch.StartNew();
            while ((await PipeClient.StartWith(copy, locking)).Answer!.Code != Code.Taken)
            {
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "Alone, it does not lock.");
                await Task.Delay(200, stop);
            }
        }
        finally
        {
            try { File.Delete(copy); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// A peer that does not read what it is sent, more than a pipe holds, and stays. Its standard error is given a pipe of
    /// this process, whose end shows that the peer neither writes to it nor holds it.
    /// </summary>
    [Fact]
    public async Task AnAnswerCountsAndTheStandardErrorStaysHere()
    {
        OnlyOnWindows();
        var file = Environment.GetEnvironmentVariable("FAST_PEER_CSHARP");
        Assert.SkipWhen(file is null, "FAST_PEER_CSHARP names the program to start.");
        var stop = TestContext.Current.CancellationToken;
        const int errorNumber = -12;
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var mine = GetStdHandle(errorNumber);
        var request = new Request("deaf", new WordAction([.. Enumerable.Repeat(Files[0], 10_000)]));
        Environment.SetEnvironmentVariable("FAST_PEER_DEAF", "1");
        var clock = Stopwatch.StartNew();
        try
        {
            Assert.NotEqual(0, SetStdHandle(errorNumber, error.ClientSafePipeHandle.DangerousGetHandle()));
            var reply = await PipeClient.StartWith(file, request);
            Assert.Equal((Delivery.Answered, Code.Taken), (reply.Delivery, reply.Answer!.Code));
            Assert.InRange(clock.ElapsedMilliseconds, 0, 12_000);
        }
        finally
        {
            _ = SetStdHandle(errorNumber, mine);
            Environment.SetEnvironmentVariable("FAST_PEER_DEAF", null);
        }
        error.DisposeLocalCopyOfClientHandle();
        var said = new StreamReader(error).ReadToEndAsync(stop);
        Assert.Equal("", await said.WaitAsync(TimeSpan.FromSeconds(5), stop));
    }

    [DllImport("kernel32")]
    private static extern nint GetStdHandle(int number);
    [DllImport("kernel32")]
    private static extern int SetStdHandle(int number, nint handle);

    [Fact]
    public async Task AnAnswerCutOffIsNoAnswer()
    {
        OnlyOnWindows();
        var stop = TestContext.Current.CancellationToken;
        await using var place = PipeServer.MakePlace(Identity.OfThisProgram(), FastProgram.FastNotes, first: true);
        var serving = Task.Run(async () =>
        {
            await place.WaitForConnectionAsync(stop);
            await place.Receive(Format.Most, stop);
            // The length says 100 bytes, and one comes.
            await place.WriteAsync(new byte[] { 100, 0, 0, 0, (byte)'{' }, stop);
            place.WaitForPipeDrain();
            place.Disconnect();
        }, stop);
        Assert.Equal(Delivery.NoAnswer, (await PipeClient.Ask(FastProgram.FastNotes, ThisFile, Word)).Delivery);
        await serving;
    }

    /// <summary>Takes a request and does not answer it until told to.</summary>
    private sealed class Held : IReceiver
    {
        public readonly TaskCompletionSource Entered = new(), Release = new();

        public bool Offers(string action) => true;

        public async ValueTask<Answer> Take(Request request, int caller)
        {
            Entered.SetResult();
            await Release.Task;
            return new(Code.Taken);
        }
    }

    [Fact]
    public async Task StoppingWhileARequestIsHandledLeavesItWithoutAnAnswer()
    {
        OnlyOnWindows();
        var stop = TestContext.Current.CancellationToken;
        var receiver = new Held();
        var server = new PipeServer(FastProgram.FastVault, receiver);
        var asked = PipeClient.Ask(FastProgram.FastVault, ThisFile, Word);
        await receiver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), stop);
        // The receiver keeps its place; stopping does not wait for it for good.
        var clock = Stopwatch.StartNew();
        server.Dispose();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 4000);
        receiver.Release.SetResult();
        Assert.Equal(Delivery.NoAnswer, (await asked).Delivery);
    }

    /// <summary>The other direction between the two languages: the peer in Rust asks the open one in C#.</summary>
    private static async Task ACallerInRustIsKnown(string file, string rust)
    {
        var stop = TestContext.Current.CancellationToken;
        using var process = Process.Start(new ProcessStartInfo(rust, ["--ask", file]) { RedirectStandardOutput = true })!;
        try
        {
            var printed = await process.StandardOutput.ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(15), stop);
            await process.WaitForExitAsync(stop).WaitAsync(TimeSpan.FromSeconds(10), stop);
            Assert.Equal((0, $"{process.Id}"), (process.ExitCode, printed.Trim()));
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    [Fact]
    public void OneHandleForBothDoesNotGetTwoOwners()
    {
        OnlyOnWindows();
        var handle = File.OpenHandle(ThisFile, share: FileShare.ReadWrite | FileShare.Delete);
        // Its owner from here on is one of the two below.
        handle.SetHandleAsInvalid();
        var (input, output) = StandardRequest.Owners(handle.DangerousGetHandle(), handle.DangerousGetHandle());
        using (input)
        using (output) Assert.NotEqual(input!.DangerousGetHandle(), output!.DangerousGetHandle());
    }

    private static async Task TheSecondProcessSaysThatThereWasNoAnswer(string file)
    {
        var stop = TestContext.Current.CancellationToken;
        var status = new Request("printed", new StatusAction(Files));
        using var process = Process.Start(new ProcessStartInfo(file, "--request") { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(status.ToText().Text!, stop);
            process.StandardInput.Close();
            var printed = await process.StandardOutput.ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(15), stop);
            await process.WaitForExitAsync(stop).WaitAsync(TimeSpan.FromSeconds(10), stop);
            using var answer = JsonDocument.Parse(printed);
            Assert.Equal((9, "printed", 0), (answer.RootElement.GetProperty("code").GetInt32(), answer.RootElement.GetProperty("request_id").GetString(), process.ExitCode));
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    /// <summary>
    /// Starts the program with an answer larger than the pipe holds and never reads it. It becomes the window all the
    /// same, and ends by itself.
    /// </summary>
    private static async Task AnAnswerThatIsNotReadDoesNotKeepTheProgram(FastProgram program, string file)
    {
        var stop = TestContext.Current.CancellationToken;
        var big = new Request("big", new WordAction([.. Enumerable.Repeat(Files[0], 101)]));
        using var process = Process.Start(new ProcessStartInfo(file, "--request") { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(big.ToText().Text!, stop);
            process.StandardInput.Close();
            // The pipe answers just before the program begins to write its answer. Asking through the pipe does not read
            // what the program printed, so that pipe stays full.
            var waited = Stopwatch.StartNew();
            while ((await PipeClient.Ask(program, file, Word with { Id = "poll" })).Delivery != Delivery.Answered)
            {
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "Its pipe does not answer.");
                await Task.Delay(50, stop);
            }
            // "end" comes while the program still writes. It waits for it only once the answer is written or given up,
            // and ends 2 s later.
            var sinceEnd = Stopwatch.StartNew();
            Assert.Equal(Delivery.Answered, (await PipeClient.Ask(program, file, Word with { Id = "end" })).Delivery);
            // Had the answer got out, the program would have ended by now: so it did meet a pipe that was full.
            var left = TimeSpan.FromSeconds(4) - sinceEnd.Elapsed;
            if (left > TimeSpan.Zero) await Task.Delay(left, stop);
            Assert.False(process.HasExited, "It has not waited for its answer to be read.");
            // Writing may take 5 s and the end 2 s more: should writing be allowed much longer, this fails.
            left = TimeSpan.FromSeconds(10) - sinceEnd.Elapsed;
            await process.WaitForExitAsync(stop).WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, stop);
            Assert.Equal(0, process.ExitCode);
            // Not all of the answer got out. It may be nothing: when Windows calls off a write to a pipe that is not yet
            // done, it takes back all of it.
            Assert.InRange((await process.StandardOutput.ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(10), stop)).Length, 0, 199_999);
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    /// <summary>
    /// What C code would write after the take-over goes to NUL, and the noted handles are closed all the same: the output
    /// ends while the program still runs.
    /// </summary>
    [Theory]
    [InlineData("FAST_PEER_CSHARP", false)]
    [InlineData("FAST_PEER_CSHARP", true)]
    [InlineData("FAST_PEER_RUST", false)]
    [InlineData("FAST_PEER_RUST", true)]
    public async Task TheHandlesThatTheCRuntimeNotedAreTurnedToNul(string variable, bool shared)
    {
        OnlyOnWindows();
        var file = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(file is null, $"{variable} names the program to start.");
        var stop = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo(file, "--request") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["FAST_PEER_CRT"] = shared ? "shared" : "own";
        using var process = Process.Start(start)!;
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(Word.ToText().Text!, stop);
            process.StandardInput.Close();
            var printed = await process.StandardOutput.ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(15), stop);
            Assert.False(process.HasExited);
            // Nothing but the answer, or this would not be read.
            using var answer = JsonDocument.Parse(printed);
            var result = answer.RootElement.GetProperty("result");
            // ucrtbase.dll and msvcrt.dll, and in Rust also the copy that the program has inside.
            var runtimes = result.GetProperty("runtimes").EnumerateArray().ToArray();
            var count = variable == "FAST_PEER_RUST" ? 3 : 2;
            Assert.Equal(count, runtimes.Length);
            foreach (var runtime in runtimes)
            {
                Assert.Equal([true, true, shared], runtime.GetProperty("turned").EnumerateArray().Select(e => e.GetBoolean()));
                Assert.Equal([3, 3], runtime.GetProperty("written").EnumerateArray().Select(e => e.GetInt32()));
            }
            process.Kill();
            Assert.Equal(shared ? "" : string.Concat(Enumerable.Repeat("crt", count)), await process.StandardError.ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(10), stop));
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    /// <summary>
    /// The program is started as _spawn of the C runtime does it, with the handles handed on for its C runtimes. A
    /// runtime that it loads after the take-over must not find them there.
    /// </summary>
    [Theory]
    [InlineData("FAST_PEER_CSHARP")]
    [InlineData("FAST_PEER_RUST")]
    public async Task ARuntimeThatIsLoadedLaterNotesNoneOfTheHandlesHandedOn(string variable)
    {
        OnlyOnWindows();
        var file = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(file is null, $"{variable} names the program to start.");
        var stop = TestContext.Current.CancellationToken;
        // A copy under a name of its own is a C runtime that nothing has loaded yet.
        var late = Path.Combine(AppContext.BaseDirectory, $"late-{Guid.NewGuid():N}.dll");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ucrtbase.dll"), late);
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        AnonymousPipeServerStream[] pipes = [input, output, error];
        nint[] passed = [.. pipes.Select(p => p.ClientSafePipeHandle.DangerousGetHandle())];
        Process? process = null;
        try
        {
            Environment.SetEnvironmentVariable("FAST_PEER_CRT", "passed");
            Environment.SetEnvironmentVariable("FAST_PEER_CRT_LATE", late);
            try { process = StartWithHandlesForTheRuntime(file, passed); }
            finally
            {
                Environment.SetEnvironmentVariable("FAST_PEER_CRT", null);
                Environment.SetEnvironmentVariable("FAST_PEER_CRT_LATE", null);
            }
            foreach (var pipe in pipes) pipe.DisposeLocalCopyOfClientHandle();
            await input.WriteAsync(Word.ToText().Text!, stop);
            input.Dispose();
            var printed = await new StreamReader(output).ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(15), stop);
            using var answer = JsonDocument.Parse(printed);
            var result = answer.RootElement.GetProperty("result");
            // Those loaded at the start had noted what was handed on: standard input and output of it were replaced.
            foreach (var runtime in result.GetProperty("runtimes").EnumerateArray())
                Assert.Equal([true, true, false], runtime.GetProperty("turned").EnumerateArray().Select(e => e.GetBoolean()));
            // The later one has none for the two, and standard error as it is.
            Assert.Equal([-2, -2, (long)passed[2]], result.GetProperty("late").EnumerateArray().Select(e => e.GetInt64()));
        }
        finally
        {
            if (process is not null)
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit(10_000);
                process.Dispose();
            }
            try { File.Delete(late); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Hands the three handles on as _spawn does: their number, a byte of flags for each, then the handles.</summary>
    private static Process StartWithHandlesForTheRuntime(string file, nint[] handles)
    {
        const byte openPipe = 0x01 | 0x08;
        const int useHandles = 0x100;
        byte[] notes = [3, 0, 0, 0, openPipe, openPipe, openPipe, .. handles.SelectMany(h => BitConverter.GetBytes((long)h))];
        var pinned = GCHandle.Alloc(notes, GCHandleType.Pinned);
        try
        {
            var startup = new StandardRequest.StartupInfo
            {
                Size = (uint)Marshal.SizeOf<StandardRequest.StartupInfo>(), Flags = useHandles, Input = handles[0], Output = handles[1],
                Error = handles[2], Reserved2Size = (ushort)notes.Length, Reserved2 = pinned.AddrOfPinnedObject(),
            };
            Assert.NotEqual(0, CreateProcessW(file, $"\"{file}\" --request\0".ToCharArray(), 0, 0, 1, 0, 0, 0, ref startup, out var made));
            var process = Process.GetProcessById((int)made.ProcessId);
            _ = CloseHandle(made.Process);
            _ = CloseHandle(made.Thread);
            return process;
        }
        finally { pinned.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern int CreateProcessW(string application, char[] command, nint process, nint thread, int inherit, uint flags,
        nint environment, nint directory, ref StandardRequest.StartupInfo startup, out ProcessInformation information);
    [DllImport("kernel32")]
    private static extern int CloseHandle(nint handle);

    [Theory]
    [InlineData("FAST_PEER_CSHARP", "")]
    [InlineData("FAST_PEER_CSHARP", """{"version":1,"request_id":"r1",""")]
    [InlineData("FAST_PEER_RUST", "")]
    [InlineData("FAST_PEER_RUST", """{"version":1,"request_id":"r1",""")]
    [InlineData("FAST_PEER_CSHARP", "", true)]
    [InlineData("FAST_PEER_RUST", "", true)]
    public async Task InputThatDoesNotEndIsGivenUp(string variable, string sent, bool trickled = false)
    {
        OnlyOnWindows();
        var file = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(file is null, $"{variable} names the program to start.");
        var stop = TestContext.Current.CancellationToken;
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(new ProcessStartInfo(file, "--request") { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        try
        {
            // Held open until the program has ended.
            await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(sent), stop);
            await process.StandardInput.BaseStream.FlushAsync(stop);
            var ended = process.WaitForExitAsync(stop);
            // A byte every half second: the time is for the whole request, not for each part of it.
            while (trickled && !ended.IsCompleted && clock.ElapsedMilliseconds < 30_000)
            {
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(" "u8.ToArray(), stop);
                    await process.StandardInput.BaseStream.FlushAsync(stop);
                }
                // It may have ended in the meantime.
                catch (IOException) { break; }
                await Task.WhenAny(ended, Task.Delay(500, stop));
            }
            // The time counts from before the program starts, which may take long on a busy computer.
            await ended.WaitAsync(TimeSpan.FromSeconds(30), stop);
            Assert.InRange(clock.ElapsedMilliseconds, 4500, 30_000);
            Assert.Equal((2, ""), (process.ExitCode, await process.StandardOutput.ReadToEndAsync(stop).WaitAsync(TimeSpan.FromSeconds(10), stop)));
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
