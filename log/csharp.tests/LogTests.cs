using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Xunit;

namespace Fast.Log.Tests;

public sealed class LogTests
{
    private const string Secret = "sesame";
    private static readonly Version Version = new(1, 2, 3);

    private enum Stage { Save, Draw }

    /// <summary>A folder of its own below the build folder, never one of the person.</summary>
    private readonly string _folder = Path.Combine(AppContext.BaseDirectory, "logs", Guid.NewGuid().ToString("N"));

    private ErrorLog Open() => ErrorLog.Open(_folder, Version) ?? throw new InvalidOperationException();

    private string LogFile => Path.Combine(_folder, "Logs", "errors.log");

    /// <summary>The lines without their time, which differs.</summary>
    private string[] Lines()
    {
        using var file = new StreamReader(new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var text = file.ReadToEnd();
        Assert.DoesNotContain(Secret, text);
        Assert.True(text.Length == 0 || text.EndsWith('\n'));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(lines, line => Assert.Matches(@"^20\d\d-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z ", line));
        return [.. lines.Select(line => line[25..])];
    }

    private static Exception Thrown(Exception error)
    {
        try { throw error; }
        catch (Exception e) { return e; }
    }

    [Theory]
    [InlineData("1.8.2.1", "1.8.2.1")]
    [InlineData("0.2.0.0", "0.2.0.0")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2")]
    [InlineData(null, "unknown")]
    public void TheLogKeepsAllSuppliedVersionParts(string? supplied, string expected)
    {
        var log = ErrorLog.Open(_folder, supplied is null ? null : new Version(supplied));
        Assert.NotNull(log);
        log.Error("Save", null, 5, "a.cs", 7);
        log.Close();
        Assert.Equal($"version={expected} kind=error stage=Save at=a.cs:7 code=0x00000005", Assert.Single(Lines()));
    }

    [Fact]
    public void ErrorsAreNotedWithoutTheirMessages()
    {
        var log = Open();
        log.Error("Save", Thrown(new IOException(Secret, new Win32Exception(5, Secret))), null, $@"C:\Users\{Secret}\src\App\Save.cs", 7);
        log.Error("Save", null, unchecked((int)0xC0000005), "/a/b/Session.cs", 8);
        log.Close();
        Assert.Equal([
            "version=1.2.3 kind=error stage=Save at=Save.cs:7 type=IOException hr=0x80131620 stack=LogTests.Thrown inner=Win32Exception hr=0x80004005 win32=5",
            "version=1.2.3 kind=error stage=Save at=Session.cs:8 code=0xC0000005",
        ], Lines());
    }

    [Fact]
    public void WhatWasCalledOffIsNoError()
    {
        var log = Open();
        log.Error("Save", new TaskCanceledException(Secret), null, "a.cs", 1);
        log.Error("Save", new AggregateException(new OperationCanceledException()), null, "a.cs", 1);
        log.Error("Save", new AggregateException(new OperationCanceledException(), new TimeoutException(Secret)), null, "a.cs", 1);
        log.Close();
        Assert.Equal(["version=1.2.3 kind=error stage=Save at=a.cs:1 type=TimeoutException hr=0x80131505"], Lines());
    }

    /// <summary>A real timeout of HttpClient and others arrives as a cancellation.</summary>
    [Fact]
    public void ATimeoutThatLooksLikeACancellationIsNoted()
    {
        var log = Open();
        log.Error("Save", new TaskCanceledException(Secret, new TimeoutException(Secret)), null, "a.cs", 1);
        log.Error("Save", new AggregateException(new OperationCanceledException(), new OperationCanceledException(Secret, new TimeoutException())), null, "a.cs", 2);
        log.Error("Save", new OperationCanceledException(Secret, new IOException()), null, "a.cs", 3);
        log.Close();
        Assert.Equal([
            "version=1.2.3 kind=error stage=Save at=a.cs:1 type=TaskCanceledException hr=0x8013153B inner=TimeoutException hr=0x80131505",
            "version=1.2.3 kind=error stage=Save at=a.cs:2 type=OperationCanceledException hr=0x8013153B inner=TimeoutException hr=0x80131505",
        ], Lines());
    }

    [Fact]
    public void OnlyTheNameOfASourceFileIsNoted()
    {
        var log = Open();
        log.Error("Save", null, 1, $@"C:\Users\{Secret}\{Secret}.docx", 3);
        log.Error("Save", null, 1, $"/{Secret}/{Secret}", 4);
        log.Error("Save", null, 1, "/a/Session.CS", 5);
        // A folder named src further up is no reason to tell the folders below it.
        log.Error("Save", null, 1, $"/x/src/{Secret}/tool/Made.cs", 6);
        log.Close();
        Assert.Equal(["at=?:3", "at=?:4", "at=Session.CS:5", "at=Made.cs:6"], Lines().Select(line => line.Split(' ')[3]));
    }

    private const string Deep = "LogTests." + nameof(FailSoDeepThatTheNamesOfTheCallsDoNotFitInOneLine);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void FailSoDeepThatTheNamesOfTheCallsDoNotFitInOneLine(int depth, Exception error)
    {
        if (depth == 0) throw error;
        FailSoDeepThatTheNamesOfTheCallsDoNotFitInOneLine(depth - 1, error);
        GC.KeepAlive(error);
    }

    private static Exception ThrownDeep(Exception error)
    {
        try { FailSoDeepThatTheNamesOfTheCallsDoNotFitInOneLine(20, error); }
        catch (Exception e) { return e; }
        throw new InvalidOperationException();
    }

    /// <summary>The names in each stack of a line, the outermost exception first.</summary>
    private static string[][] Stacks(string line) =>
        [.. line.Split(' ').Where(part => part.StartsWith("stack=", StringComparison.Ordinal)).Select(part => part[6..].Split(','))];

    [Fact]
    public void LongStacksTakeNothingFromWhatFollowsThem()
    {
        var log = Open();
        var error = ThrownDeep(new IOException(Secret, ThrownDeep(new InvalidOperationException(Secret, ThrownDeep(new Win32Exception(5, Secret))))));
        for (var i = 0; i < 10; i++) log.Error("Save", error, null, "a.cs", 1);
        log.Close();
        var line = Lines()[^1];
        Assert.Matches(@"^version=1\.2\.3 kind=error stage=Save at=a\.cs:1 type=IOException hr=0x80131620 stack=\S+ inner=InvalidOperationException hr=0x80131509 stack=\S+ inner=Win32Exception hr=0x80004005 win32=5 stack=\S+ count=10$", line);
        // With the time and the end of the line.
        Assert.InRange(25 + line.Length + 1, ErrorLog.MostBytes - Deep.Length, ErrorLog.MostBytes);
        var stacks = Stacks(line);
        Assert.All(stacks, stack => Assert.All(stack, name => Assert.Equal(Deep, name)));
        Assert.InRange(stacks.Max(stack => stack.Length) - stacks.Min(stack => stack.Length), 0, 1);
    }

    [Fact]
    public void RoomThatOneStackLeavesGoesToTheOthers()
    {
        var log = Open();
        var inner = ThrownDeep(new InvalidOperationException(Secret));
        log.Error("Save", Thrown(new IOException(Secret, inner)), null, "a.cs", 1);
        log.Error("Save", inner, null, "a.cs", 2);
        log.Close();
        var lines = Lines();
        var (two, one) = (Stacks(lines[0]), Stacks(lines[1]));
        Assert.Equal(["LogTests.Thrown"], two[0]);
        // Far more than half of what a single stack gets.
        Assert.InRange(two[1].Length, one[0].Length - 2, one[0].Length);
        Assert.All(lines, line => Assert.InRange(25 + line.Length + 1, ErrorLog.MostBytes - Deep.Length, ErrorLog.MostBytes));
    }

    /// <summary>Another code, or another cause further in, is another error. A message makes no difference.</summary>
    [Fact]
    public void ErrorsThatDifferInAnyLayerAreCountedApart()
    {
        var log = Open();
        Exception[] errors =
        [
            new Win32Exception(5), new Win32Exception(32),
            new InvalidOperationException("a", new IOException()),
            new InvalidOperationException("a", new TimeoutException()),
            new InvalidOperationException("a", new Win32Exception(5)),
            new InvalidOperationException("a", new Win32Exception(32)),
            new InvalidOperationException("a", new IOException("a", 1)),
            new InvalidOperationException("a", new IOException("a", 2)),
            new InvalidOperationException("a", new IOException("a", new Win32Exception(5))),
            new InvalidOperationException("a", new IOException("a", new Win32Exception(32))),
        ];
        foreach (var error in errors) log.Error("Save", error, null, "a.cs", 1);
        log.Error("Save", new Win32Exception(5, Secret), null, "a.cs", 1);
        log.Error("Save", new InvalidOperationException(Secret, new IOException(Secret)), null, "a.cs", 1);
        log.Close();
        Assert.Equal(errors.Length, Lines().Length);
    }

    [Fact]
    public void ErrorsBeyondThoseCountedOnTheirOwnShareOneCount()
    {
        var log = Open();
        for (var code = 0; code < 64; code++) log.Error("Draw", null, code, "a.cs", 1);
        // One new kind over and over, then many new ones once each: together they are 1000.
        for (var i = 0; i < 50; i++) log.Error("Draw", null, 1000, "a.cs", 1);
        for (var code = 0; code < 950; code++) log.Error("Draw", null, 2000 + code, "a.cs", 1);
        // One that is counted on its own goes on as before.
        for (var i = 0; i < 9; i++) log.Error("Draw", null, 0, "a.cs", 1);
        log.Close();
        var lines = Lines();
        Assert.Equal(64 + 5, lines.Length);
        Assert.All(lines[64..68], line => Assert.DoesNotContain("count=", line));
        Assert.EndsWith("code=0x00000000 count=10", lines[68]);
    }

    /// <summary>Holds the lock that writing takes, as a write that hangs does, until disposed of.</summary>
    private sealed class Hang : IDisposable
    {
        private readonly ManualResetEventSlim _held = new(), _release = new();
        private readonly Thread _thread;

        public Hang(ErrorLog log)
        {
            _thread = new Thread(() =>
            {
                lock (log.Writing)
                {
                    _held.Set();
                    _release.Wait();
                }
            });
            _thread.Start();
            _held.Wait();
        }

        public void Dispose()
        {
            _release.Set();
            _thread.Join();
        }
    }

    private static TimeSpan Took(Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed;
    }

    [Fact]
    public void AfterOneWaitInVainErrorsDoNotWaitUntilAWriteGoesThrough()
    {
        var log = Open();
        var line = 0;
        void Note() => log.Error("Save", null, 1, "a.cs", ++line);
        using (new Hang(log))
        {
            Note();
            // Each would take a second if it waited.
            Assert.InRange(Took(() => { for (var i = 0; i < 30; i++) Note(); }), TimeSpan.Zero, TimeSpan.FromSeconds(15));
            // A crash still waits.
            Assert.InRange(Took(() => log.Crash(null)), TimeSpan.FromMilliseconds(900), TimeSpan.MaxValue);
        }
        Assert.Empty(Lines());
        Note();
        using (new Hang(log))
            Assert.InRange(Took(Note), TimeSpan.FromMilliseconds(900), TimeSpan.MaxValue);
        log.Close();
        Assert.Single(Lines());
    }

    [Fact]
    public void AProgramRaisedThroughUacGetsNoLog()
    {
        Assert.Null(ErrorLog.Open(_folder, Version, () => true));
        Assert.Null(ErrorLog.Open(_folder, Version, () => throw new UnauthorizedAccessException()));
        Assert.False(Directory.Exists(_folder));
        var log = ErrorLog.Open(_folder, Version, () => false);
        Assert.NotNull(log);
        log.Close();
    }

    /// <summary>The kinds of a token are 1, the default, 2, full, and 3, limited.</summary>
    [Fact]
    public void OnlyAFullTokenOrNoAnswerCountsAsRaised()
    {
        Assert.True(ErrorLog.CountsAsRaised(1, 2));
        Assert.True(ErrorLog.CountsAsRaised(0, 1));
        Assert.False(ErrorLog.CountsAsRaised(1, 1));
        Assert.False(ErrorLog.CountsAsRaised(1, 3));
    }

    /// <summary>A program compiled ahead of time may not know the name of a method.</summary>
    [Fact]
    public void ACallWithoutANameIsNotedByItsPlace()
    {
        Assert.Equal("Type.Method", ErrorLog.Call("Some.Name.Type", "Method", 0x1000, 0x2A2B));
        Assert.Equal("1A2B", ErrorLog.Call(null, null, 0x1000, 0x2A2B));
        Assert.Null(ErrorLog.Call(null, null, 0, 0x2A2B));
        Assert.Null(ErrorLog.Call(null, null, 0x1000, 0x1000));
        Assert.Null(ErrorLog.Call(null, null, 0x2000, 0x1000));
    }

    /// <summary>The lines that both languages write alike, and those only C# does (<c>../cases/lines.txt</c>).</summary>
    [Fact]
    public void LinesAreAsTheSharedSampleHasThem()
    {
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "lines.txt"))
            .Where(line => line.StartsWith("both ", StringComparison.Ordinal) || line.StartsWith("csharp ", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf(' ') + 1)..].Replace("{file}", "Save.cs"))
            .ToArray();
        Open().Close();
        var log = Open();
        const string file = "/app/src/Save.cs";
        for (var i = 0; i < 10; i++) log.Error("Save", null, 5, file, 7);
        log.Error("Open", new IOException(Secret, new Win32Exception(5, Secret)), null, file, 8);
        log.Crash(new InvalidOperationException(Secret));
        for (var repeat = 0; repeat < 1000; repeat++)
            for (var line = 0; line < 64; line++) log.Error("Draw", null, 1, "a.cs", line);
        log.Close();
        var lines = Lines();
        string[] compared = [.. lines[..5], lines[^1]];
        Assert.Equal(expected.Length, compared.Length);
        foreach (var (wanted, line) in expected.Zip(compared))
        {
            if (wanted.EndsWith("{time}", StringComparison.Ordinal))
                Assert.Matches("^" + System.Text.RegularExpressions.Regex.Escape(wanted[..^6]) + @"20\d\d-\d\d-\d\dT[\d:.]{12}Z$", line);
            else Assert.Equal(wanted, line);
        }
    }

    [Theory]
    [InlineData("half a line", "half a line\n")]
    [InlineData("a line\n", "a line\n")]
    [InlineData("", "")]
    public void ALineThatWasCutOffIsEndedFirst(string before, string kept)
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Logs"));
        File.WriteAllText(LogFile, before);
        var log = Open();
        log.Error("Save", null, 1, "a.cs", 1);
        log.Close();
        var text = File.ReadAllText(LogFile);
        Assert.StartsWith(kept + "20", text);
    }

    [Fact]
    public void ALogStartsAlsoWhenTheCutOffLineCannotBeEnded()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows keeps others from writing into a locked part of a file.");
            return;
        }
        Directory.CreateDirectory(Path.Combine(_folder, "Logs"));
        File.WriteAllText(LogFile, "half a line");
        using var other = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Where the line end would go.
        other.Lock(other.Length, 1);
        var log = ErrorLog.Open(_folder, Version);
        other.Unlock(other.Length, 1);
        Assert.NotNull(log);
        log.Error("Save", null, 1, "a.cs", 1);
        log.Close();
        using var read = new StreamReader(new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        Assert.Contains("kind=error stage=Save", read.ReadToEnd());
    }

    [Fact]
    public void AThreadThatHangsWhileItWritesHoldsUpNoOther()
    {
        var log = Open();
        using ManualResetEventSlim held = new(), release = new();
        var hanging = new Thread(() =>
        {
            lock (log.Writing)
            {
                held.Set();
                release.Wait();
            }
        });
        hanging.Start();
        held.Wait(TestContext.Current.CancellationToken);
        var other = new Thread(() => log.Error("Save", null, 1, "a.cs", 1)) { IsBackground = true };
        other.Start();
        var returned = other.Join(TimeSpan.FromSeconds(10));
        release.Set();
        hanging.Join();
        other.Join();
        log.Close();
        Assert.True(returned);
    }

    [Fact]
    public void AnErrorThatRepeatsIsCounted()
    {
        var log = Open();
        for (var i = 0; i < 1234; i++) log.Error("Draw", null, 1, "a.cs", 1);
        log.Close();
        Assert.Equal(["", " count=10", " count=100", " count=1000"], Lines().Select(line => line[(line.IndexOf("0x00000001", StringComparison.Ordinal) + 10)..]));
    }

    [Fact]
    public void ACountStaysAtItsHighestNumber()
    {
        var log = Open();
        for (var code = 0; code < 64; code++) log.Error("Draw", null, code, "a.cs", 1);
        object? Field(string name) => typeof(ErrorLog).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(log);
        var seen = (Dictionary<(string, string, int, string), int>)Field("_seen")!;
        var key = seen.Keys.First();
        seen[key] = int.MaxValue;
        typeof(ErrorLog).GetField("_others", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(log, int.MaxValue);
        log.Error("Draw", null, int.Parse(key.Item4[2..], NumberStyles.HexNumber), "a.cs", 1);
        log.Error("Draw", null, 1000, "a.cs", 1);
        Assert.Equal(int.MaxValue, seen[key]);
        Assert.Equal(int.MaxValue, Field("_others"));
        log.Close();
    }

    [Fact]
    public void TheFileDoesNotGrowWithoutEnd()
    {
        for (var run = 0; run < 12; run++)
        {
            var log = Open();
            // Different errors beyond those counted on their own share a count, so the volume comes from repeats.
            var stage = new string('a', 2000);
            for (var repeat = 0; repeat < 1000; repeat++)
                for (var line = 0; line < 64; line++) log.Error(stage, null, 1, "a.cs", line);
            log.Crash(new InvalidOperationException(Secret));
            log.Close();
            Assert.Equal(["version=1.2.3 kind=full", "version=1.2.3 kind=crash stage=Unhandled type=InvalidOperationException hr=0x80131509"], Lines()[^2..]);
        }
        const int most = ErrorLog.PutAside + (ErrorLog.MostErrors + 2) * ErrorLog.MostBytes;
        Assert.InRange(new FileInfo(LogFile).Length, 1, most);
        Assert.InRange(new FileInfo(Path.Combine(_folder, "Logs", "errors.previous.log")).Length, ErrorLog.PutAside + 1, most);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_folder, "Logs")).Length);
    }

    [Theory]
    [InlineData(ErrorLog.TooLarge, false)]
    [InlineData(ErrorLog.TooLarge + 1, true)]
    public void AFileThatStaysTooLargeGetsNoMoreErrors(int size, bool full)
    {
        var logs = Path.Combine(_folder, "Logs");
        // A folder stands where the file would be put aside, so it stays on every system.
        Directory.CreateDirectory(Path.Combine(logs, "errors.previous.log", "in-the-way"));
        using (var file = File.Create(LogFile)) file.SetLength(size);
        // As a run that did not end leaves it.
        File.WriteAllText(Path.Combine(logs, "running"), "x");
        var log = Open();
        for (var line = 0; line < 3; line++) log.Error("Draw", null, 1, "a.cs", line);
        log.Crash(new InvalidOperationException(Secret));
        log.Close();
        var added = File.ReadAllText(LogFile)[size..].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] errors = full ? ["kind=full"] : ["kind=error", "kind=error", "kind=error"];
        Assert.Equal(["kind=interrupted", .. errors, "kind=crash"], added.Select(line => line.Split(' ')[2]));
    }

    [Fact]
    public void ARunWithoutAnEndIsNotedByTheNext()
    {
        Open().Close();
        var second = Open();
        Assert.Matches(@"^version=1\.2\.3 kind=interrupted previousStart=20\d\d-\d\d-\d\dT[\d:.]{12}Z$", Assert.Single(Lines()));
        // One that is still running is not taken for interrupted.
        Assert.Null(ErrorLog.Open(_folder, Version));
        second.Finish();
        second.Close();
        var third = Open();
        third.Crash(null);
        third.Close();
        Open().Close();
        Assert.Equal(2, Lines().Length);
    }

    [Fact]
    public void WordsPutIntoTheMarkDoNotReachTheLog()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Logs"));
        File.WriteAllText(Path.Combine(_folder, "Logs", "running"), Secret + "\nand more than fits into a time");
        Open().Close();
        Assert.Equal(["version=1.2.3 kind=interrupted previousStart=unknown"], Lines());
    }

    [Fact]
    public void ManyThreadsWriteWholeLines()
    {
        var log = Open();
        // No more different errors than are counted on their own; crashes make up the rest.
        Parallel.For(0, 160, i =>
        {
            if (i < 64) log.Error("Draw", null, 1, "a.cs", i);
            else log.Crash(null);
        });
        log.Close();
        Assert.Equal(160, Lines().Length);
        Assert.Equal(65, Lines().Distinct().Count());
        Assert.All(Lines(), line => Assert.Matches(@"^version=1\.2\.3 kind=(error stage=Draw at=a\.cs:\d+ code=0x00000001|crash stage=Unhandled)$", line));
    }

    [Fact]
    public void PlacesThatAreNotOursAreRefused()
    {
        Assert.Null(ErrorLog.Open("relative", Version));
        if (OperatingSystem.IsWindows())
            foreach (var wrong in new[] { @"\\localhost\share\folder", @"\\?\UNC\localhost\share\folder", @"\\.\pipe\folder" })
                Assert.Null(ErrorLog.Open(wrong, Version));
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "Logs"), "a file");
        Assert.Null(ErrorLog.Open(_folder, Version));
    }

    [Fact]
    public void LinksAreRefused()
    {
        var elsewhere = Directory.CreateDirectory(_folder + "-elsewhere").FullName;
        Directory.CreateDirectory(_folder);
        var link = Path.Combine(_folder, "Logs");
        if (OperatingSystem.IsWindows())
        {
            // A junction, because any user may make one.
            using var made = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, elsewhere]) { UseShellExecute = false })!;
            made.WaitForExit();
            Assert.Equal(0, made.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, elsewhere);
        Assert.Null(ErrorLog.Open(_folder, Version));
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
    }

    [Theory]
    [InlineData("errors.log")]
    [InlineData("running")]
    public void AFileThatIsALinkIsRefused(string name)
    {
        var logs = Directory.CreateDirectory(Path.Combine(_folder, "Logs")).FullName;
        var elsewhere = _folder + "-elsewhere";
        File.WriteAllText(elsewhere, "as it was");
        try { File.CreateSymbolicLink(Path.Combine(logs, name), elsewhere); }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is IOException or UnauthorizedAccessException)
        {
            // Not every person of Windows may make one.
            Assert.Null(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));
            return;
        }
        Assert.Null(ErrorLog.Open(_folder, Version));
        Assert.Equal("as it was", File.ReadAllText(elsewhere));
    }

    [Fact]
    public void WithoutAMarkThatOpensTheFileIsNotPutAside()
    {
        var logs = Directory.CreateDirectory(Path.Combine(_folder, "Logs")).FullName;
        Directory.CreateDirectory(Path.Combine(logs, "running"));
        File.WriteAllText(LogFile, new string('\n', ErrorLog.PutAside + 1));
        Assert.Null(ErrorLog.Open(_folder, Version));
        Assert.False(File.Exists(Path.Combine(logs, "errors.previous.log")));
    }

    [Fact]
    public void AMarkThatCannotBeWrittenCostsOnlyItself()
    {
        var log = Open();
        log.Mark.Dispose();
        log.Begin();
        log.Error("Save", null, 1, "a.cs", 1);
        log.Close();
        Assert.Single(Lines());
    }

    [Fact]
    public void OnlyAFileHeldAloneIsTriedAgain()
    {
        const int held = unchecked((int)0x80070020);
        var tries = 0;
        Assert.Equal(3, ErrorLog.OnceShared(() => ++tries < 3 ? throw new IOException(Secret, held) : tries));
        // Not for ever, and not after another error.
        Assert.Throws<IOException>(() => ErrorLog.OnceShared<int>(() => throw new IOException(Secret, held)));
        tries = 0;
        Assert.Throws<IOException>(() => ErrorLog.OnceShared<int>(() => { tries++; throw new IOException(Secret); }));
        Assert.Equal(1, tries);
    }

    [Fact]
    public void AFileHeldAloneForAMomentStillGetsALog()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows says that a file is held alone in this way.");
        Directory.CreateDirectory(Path.Combine(_folder, "Logs"));
        // A busy machine may let the file go later than the log waits, so it has several tries. Without the wait in the
        // log each of them fails.
        ErrorLog? log = null;
        for (var attempt = 0; attempt < 5 && log is null; attempt++)
        {
            var alone = new FileStream(LogFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var release = new Thread(() =>
            {
                Thread.Sleep(30);
                alone.Dispose();
            });
            release.Start();
            log = ErrorLog.Open(_folder, Version);
            release.Join();
        }
        Assert.NotNull(log);
        log.Error("Save", null, 1, "a.cs", 1);
        log.Close();
        Assert.Single(Lines());
    }

    /// <summary>The only test that starts the log of this program; it is one for all of it.</summary>
    [Fact]
    public void OnlyTheFirstStartOpensAnything()
    {
        // One that fails does not count.
        Assert.False(ErrorLog.Start("relative", Version));
        var folders = Enumerable.Range(0, 8).Select(nth => Path.Combine(_folder, $"{nth}")).ToArray();
        var started = new bool[folders.Length];
        using var together = new Barrier(folders.Length);
        var threads = folders.Select((folder, nth) => new Thread(() =>
        {
            together.SignalAndWait();
            started[nth] = ErrorLog.Start(folder, Version);
        })).ToArray();
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();
        Assert.Single(started, true);
        Assert.Equal(started, folders.Select(Directory.Exists));
        Assert.False(ErrorLog.Start(Path.Combine(_folder, "later"), Version));
        Assert.False(Directory.Exists(Path.Combine(_folder, "later")));
    }

    /// <summary>Everything together, with a real crash of this very program started once more.</summary>
    [Theory]
    [InlineData("main")]
    [InlineData("thread")]
    public void ARealCrashIsNoted(string how)
    {
        using var other = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardError = true, Environment = { [CrashProgram.How] = how, [CrashProgram.Folder] = _folder } })!;
        other.StandardError.ReadToEnd();
        other.WaitForExit();
        Assert.NotEqual(0, other.ExitCode);
        Assert.Matches(@"^version=1\.2\.3 kind=error stage=Save at=LogTests\.cs:\d+ type=IOException hr=0x80131620$", Lines()[0]);
        Assert.StartsWith("version=1.2.3 kind=crash stage=Unhandled type=InvalidOperationException hr=0x80131509 stack=LogTests+CrashProgram.Break,", Lines()[1]);
        Assert.Equal(2, Lines().Length);
    }

    internal static class CrashProgram
    {
        public const string How = "FAST_LOG_TEST_CRASH", Folder = "FAST_LOG_TEST_FOLDER";

        /// <summary>Runs before the test program starts, and only when a test asked for a crash.</summary>
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void Run()
        {
            if (Environment.GetEnvironmentVariable(How) is not { Length: > 0 } how) return;
            if (!ErrorLog.Start(Environment.GetEnvironmentVariable(Folder)!, Version)) Environment.Exit(0);
            // Twice, as two parts of a program may: the crash is still noted once.
            ErrorLog.CatchCrashes();
            ErrorLog.CatchCrashes();
            ErrorLog.Error(Stage.Save, new IOException(Secret));
            if (how == "thread")
            {
                var thread = new Thread(Break);
                thread.Start();
                thread.Join();
            }
            Break();
        }

        private static void Break() => throw new InvalidOperationException(Secret);
    }
}
