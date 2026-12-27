using System.ComponentModel;
using System.Diagnostics;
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
        log.Close();
        Assert.Equal(["at=?:3", "at=?:4", "at=Session.CS:5"], Lines().Select(line => line.Split(' ')[3]));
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
    public void TheFileDoesNotGrowWithoutEnd()
    {
        for (var run = 0; run < 12; run++)
        {
            var log = Open();
            for (var line = 0; line < 1000; line++) log.Error(new string('a', 2000), null, 1, "a.cs", line);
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
        Parallel.For(0, 160, i => log.Error("Draw", null, 1, "a.cs", i));
        log.Close();
        Assert.Equal(160, Lines().Distinct().Count());
        Assert.All(Lines(), line => Assert.Matches(@"^version=1\.2\.3 kind=error stage=Draw at=a\.cs:\d+ code=0x00000001$", line));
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
