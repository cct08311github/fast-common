using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fast.Log;

/// <summary>
/// Notes what went wrong, so that it can be found later. <c>../SPEC.md</c> describes the file.
/// Only numbers and words that are part of the program can reach the file. The message of an exception never does, as it
/// may hold a path or something a person has typed. Nothing here throws: a program works the same without its log.
/// </summary>
/// <remarks>Only one program may use a folder at a time. A second one gets no log.</remarks>
public sealed partial class ErrorLog
{
    internal const int PutAside = 128 * 1024, MostErrors = 200, MostBytes = 1024;
    /// <summary>With a file that is still larger once it is open, one that could not be put aside, a run notes no errors.</summary>
    internal const int TooLarge = 1024 * 1024;
    private const int MostCounted = 64, MostFrames = 16, TimeLength = 24;
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private static ErrorLog? _current;

    /// <summary>Two locks, so that a write that hangs holds up no count.</summary>
    private readonly Lock _counting = new(), _writing = new();
    private readonly Dictionary<(string Stage, string File, int Line, string Cause), int> _seen = [];
    private readonly FileStream _file, _running;
    private readonly string _version;
    private int _noted;

    private ErrorLog(FileStream file, FileStream running, string version) => (_file, _running, _version) = (file, running, version);

    internal Lock Writing => _writing;

    /// <summary>
    /// Starts the log of the program below its own folder, such as <c>%LOCALAPPDATA%\FastRemote</c>. Until then, and if
    /// this fails, everything else here does nothing. A program raised through UAC gets no log: the folder belongs to
    /// someone with fewer rights. Accounts whose rights are not split cannot be told apart (<c>../SPEC.md</c>).
    /// </summary>
    public static bool Start(string folder, Version? version)
    {
        if (_current is not null || Open(folder, version) is not { } log) return false;
        _current = log;
        return true;
    }

    /// <summary>Notes what ends the program, and tasks whose failure nobody looked at.</summary>
    public static void CatchCrashes()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crashed(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => _current?.Error("Unobserved", e.Exception, null, "", 0);
    }

    /// <summary>Notes an exception that ends the program.</summary>
    public static void Crashed(Exception? error) => _current?.Crash(error);

    /// <summary>
    /// Notes that something did not work. The stage is one of the names the program has for what it does. The same error
    /// in the same place is noted the 1st, 10th, 100th time and so on.
    /// </summary>
    public static void Error<TStage>(TStage stage, Exception error, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        where TStage : struct, Enum => _current?.Error(Enum.GetName(stage) ?? "Unknown", error, null, file, line);

    /// <summary>Notes a number that says what went wrong, such as how another program ended.</summary>
    public static void Error<TStage>(TStage stage, int code, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        where TStage : struct, Enum => _current?.Error(Enum.GetName(stage) ?? "Unknown", null, code, file, line);

    /// <summary>The program ends as it should. Without this the next start notes that it was interrupted.</summary>
    public static void End() => _current?.Finish();

    internal static ErrorLog? Open(string folder, Version? version)
    {
        FileStream? file = null, running = null;
        try
        {
            if (!Path.IsPathFullyQualified(folder)) return null;
            if (OperatingSystem.IsWindows() && !(OnThisComputer(folder) && !IsRaised())) return null;
            Directory.CreateDirectory(folder);
            var logs = Path.Combine(folder, "Logs");
            if (IsLink(folder)) return null;
            Directory.CreateDirectory(logs);
            if (IsLink(logs)) return null;

            var path = Path.Combine(logs, "errors.log");
            if (OpenReal(Path.Combine(logs, "running"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) is not { } mark) return null;
            running = mark;
            if (new FileInfo(path) is { Exists: true, Length: > PutAside } && !IsLink(path))
            {
                try { File.Move(path, Path.Combine(logs, "errors.previous.log"), overwrite: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next start tries again. */ }
            }
            file = OpenReal(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
            if (file is null) { running.Dispose(); return null; }
            var log = new ErrorLog(file, running, version is null ? "unknown" : version.ToString(Math.Min(3, version.Build < 0 ? 2 : 3)));
            // As if the run had noted all that it may: the first error gets the line that says so. A file whose size cannot
            // be read counts as too large.
            try { if (file.Length > TooLarge) log._noted = MostErrors; }
            catch (Exception) { log._noted = MostErrors; }
            // The last run may have stopped in the middle of a line.
            if (EndsWithinALine(file, path)) file.Write("\n"u8);
            log.Begin();
            return log;
        }
        catch (Exception)
        {
            file?.Dispose();
            running?.Dispose();
            return null;
        }
    }

    /// <summary>What cannot be read counts as cut off: an empty line does no harm.</summary>
    private static bool EndsWithinALine(FileStream file, string path)
    {
        try
        {
            if (file.Length == 0) return false;
            using var read = OpenReal(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (read is null) return true;
            read.Seek(-1, SeekOrigin.End);
            return read.ReadByte() != '\n';
        }
        catch (Exception) { return true; }
    }

    /// <summary>Looks at how the last run ended.</summary>
    private void Begin()
    {
        Span<byte> before = stackalloc byte[TimeLength + 1];
        var read = _running.ReadAtLeast(before, before.Length, throwOnEndOfStream: false);
        if (read > 0)
        {
            // Someone else may have changed the file.
            var text = Encoding.ASCII.GetString(before[..read]);
            var isTime = DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            Write("interrupted", $" previousStart={(isTime ? text : "unknown")}");
        }
        _running.SetLength(0);
        _running.Write(Encoding.ASCII.GetBytes(Now()));
        _running.Flush();
    }

    internal void Finish()
    {
        try { _running.SetLength(0); }
        catch (Exception) { /* Then the next start says that this one was interrupted. */ }
    }

    internal void Close()
    {
        _file.Dispose();
        _running.Dispose();
    }

    internal void Crash(Exception? error)
    {
        try
        {
            // It has been told; the next start need not say it again.
            if (Write("crash", " stage=Unhandled", error)) Finish();
        }
        catch (Exception) { }
    }

    internal void Error(string stage, Exception? error, int? code, string file, int line)
    {
        try
        {
            if (error is not null && FirstFailure(error) is var first && (error = first) is null) return;
            var cause = error is null ? $"0x{code:X8}" : $"{error.GetType()} 0x{error.HResult:X8}";
            int count;
            var isFull = false;
            lock (_counting)
            {
                var key = (stage, file, line, cause);
                count = _seen.GetValueOrDefault(key) + 1;
                if (count > 1 || _seen.Count < MostCounted) _seen[key] = count;
                if (!IsPowerOfTen(count) || _noted > MostErrors) return;
                isFull = ++_noted > MostErrors;
            }
            if (isFull)
            {
                Write("full", "");
                return;
            }
            // A caller could hand over the path of a document; only the name of a source file is noted.
            var name = file[(file.LastIndexOfAny(['/', '\\']) + 1)..];
            var place = file.Length == 0 ? "" : $" at={(name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Plain(name) : "?")}:{line}";
            Write("error", $" stage={Plain(stage)}{place}{(code is null ? "" : $" code=0x{code:X8}")}", error, count > 1 ? $" count={count}" : "");
        }
        catch (Exception) { /* Not even a full disk may turn an error into a crash. */ }
    }

    private static bool IsPowerOfTen(int count)
    {
        while (count >= 10 && count % 10 == 0) count /= 10;
        return count == 1;
    }

    /// <summary>What a person called off is no error. Of a group the first real failure counts.</summary>
    private static Exception? FirstFailure(Exception error) => error switch
    {
        AggregateException group when group.InnerExceptions.Count > 0 => group.Flatten().InnerExceptions.FirstOrDefault(e => !IsCalledOff(e)),
        _ when IsCalledOff(error) => null,
        _ => error,
    };

    /// <summary>A timeout of HttpClient and others arrives as a cancellation with the timeout inside.</summary>
    private static bool IsCalledOff(Exception error) => error is OperationCanceledException { InnerException: not TimeoutException };

    private static string Now() => DateTime.UtcNow.ToString(TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>Not even a crash waits for the disk: Windows keeps what was written when the program ends.</summary>
    private bool Write(string kind, string before, Exception? error = null, string after = "")
    {
        var line = $"{Now()} version={Plain(_version)} kind={kind}{before}";
        line += Describe(error, MostBytes - 1 - line.Length - after.Length) + after;
        if (line.Length >= MostBytes) line = line[..(MostBytes - 1)];
        var bytes = Encoding.ASCII.GetBytes(line + "\n");
        // A thread that hangs while it writes must not keep the program from ending.
        if (!_writing.TryEnter(1000)) return false;
        try
        {
            _file.Write(bytes);
            return true;
        }
        catch (Exception) { return false; }
        finally { _writing.Exit(); }
    }

    /// <summary>
    /// The kinds, numbers and calls of an exception and those that led to it. When not all fits into the room, only calls
    /// are left out: the layers share what the rest leaves, and one that needs less leaves it to those after it.
    /// </summary>
    private static string Describe(Exception? error, int room)
    {
        var layers = new List<(string About, List<string> Calls)>();
        for (var depth = 0; depth < 3 && error is not null; depth++, error = error.InnerException)
        {
            var about = string.Create(CultureInfo.InvariantCulture, $"{(depth == 0 ? " type=" : " inner=")}{Plain(error.GetType().Name)} hr=0x{error.HResult:X8}");
            if (error is Win32Exception windows) about += string.Create(CultureInfo.InvariantCulture, $" win32={windows.NativeErrorCode}");
            layers.Add((about, Frames(error)));
        }
        room -= layers.Sum(layer => layer.About.Length);
        var stacks = layers.Count(layer => layer.Calls.Count > 0);
        var text = new StringBuilder();
        foreach (var (about, calls) in layers)
        {
            text.Append(about);
            if (calls.Count == 0) continue;
            var share = room / stacks--;
            var stack = new StringBuilder();
            foreach (var call in calls)
            {
                var next = stack.Length == 0 ? " stack=" : ",";
                if (stack.Length + next.Length + call.Length > share) break;
                stack.Append(next).Append(call);
            }
            room -= stack.Length;
            text.Append(stack);
        }
        return text.ToString();
    }

    private static List<string> Frames(Exception error)
    {
        try
        {
            var calls = new List<string>();
            var trace = new StackTrace(error, fNeedFileInfo: false);
            for (var i = 0; i < trace.FrameCount && calls.Count < MostFrames; i++)
            {
                if (trace.GetFrame(i) is not { } frame) continue;
                // From the runtime, never from the text an exception gives of itself.
                if (DiagnosticMethodInfo.Create(frame) is { } method)
                    calls.Add(Plain($"{method.DeclaringTypeName?[(method.DeclaringTypeName.LastIndexOf('.') + 1)..]}.{method.Name}"));
                else if (frame.GetNativeImageBase() is var image && image != 0 && frame.GetNativeIP() - image is var offset and > 0 && offset <= int.MaxValue)
                    calls.Add(string.Create(CultureInfo.InvariantCulture, $"{offset:X}"));
            }
            return calls;
        }
        catch (Exception) { return []; }
    }

    /// <summary>Our own names are plain. Should one not be, it still cannot break the line.</summary>
    private static string Plain(string text) =>
        string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+' or '<' or '>' or '`' ? c : '?'));

    private static bool OnThisComputer(string folder) =>
        folder is [var letter, ':', '\\' or '/', ..] && char.IsAsciiLetter(letter) && new DriveInfo(folder[..1]).DriveType is not DriveType.Network;

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Opens the file itself, never what a link points to.</summary>
    private static FileStream? OpenReal(string path, FileMode mode, FileAccess access, FileShare share)
    {
        // Between this look and the opening the link could still be made, but only by someone who may write here anyway.
        if ((File.Exists(path) || Directory.Exists(path)) && IsLink(path)) return null;
        try { return new FileStream(path, mode, access, share, bufferSize: 0); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsRaised()
    {
        // When Windows does not say, the program counts as raised.
        const int tokenElevationType = 18, full = 2;
        using var me = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return GetTokenInformation(me.AccessToken, tokenElevationType, out var type, sizeof(int), out _) == 0 || type == full;
    }

    [LibraryImport("advapi32")]
    private static partial int GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int size, out int needed);
}
