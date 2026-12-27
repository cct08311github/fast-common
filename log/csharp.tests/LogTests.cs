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
