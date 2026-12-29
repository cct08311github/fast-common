using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Fast.Probe;

/// <summary>
/// What a program must not be able to do inside the container. The probe itself tries the same outside of it, so that
/// "refused" cannot simply mean that the attempt is wrong. Nothing here changes anything or leaves the computer.
/// </summary>
internal static unsafe partial class Attempts
{
    /// <summary>A file made for this, a port of the probe that listens on this computer only, and the probe itself.</summary>
    public readonly record struct Targets(string File, ushort Port, uint Process);

    public const string ReadSettings = "讀取你的登錄設定";

    /// <summary>
    /// Says nothing about other computers: Windows keeps containers from this computer by a rule of its own. That there is no
    /// way out is read from the container before it runs, which must not have a single capability; nothing here tries it.
    /// </summary>
    public const string Network = "連到這台電腦上的其他程式";

    /// <summary>One thing to try.</summary>
    /// <param name="Make">Null when it worked, otherwise the error that Windows gave.</param>
    /// <param name="Refusals">The errors that say "you may not". Any other can have another cause, and so shows nothing.</param>
    public sealed record Attempt(string Name, Func<Targets, uint?> Make, uint[] Refusals);

    private const uint Denied = 5; // ERROR_ACCESS_DENIED
    private const uint OverQuota = 1816; // ERROR_NOT_ENOUGH_QUOTA: the job takes one process.
    private const uint ChildBlocked = 367; // ERROR_CHILD_PROCESS_BLOCKED: the policy on child processes, and nothing else.
    private const uint BlockedByPolicy = 0x800704EC; // ERROR_ACCESS_DISABLED_BY_POLICY as an HRESULT.

    /// <summary>A library for windows that cannot load: ERROR_MOD_NOT_FOUND or ERROR_DLL_INIT_FAILED besides refused.</summary>
    private static readonly uint[] NoWindows = [Denied, 126, 1114];

    /// <summary>
    /// WSAEACCES, WSAETIMEDOUT, and WSAEPROVIDERFAILEDINIT where not even the network's own library can start. The last,
    /// WSASYSCALLFAILURE, does not say why: as with "?", the port that listens is the witness that no connection got out, and
    /// the attempts outside, before and after, that one can be made.
    /// </summary>
    private static readonly uint[] NoNetwork = [10013, 10060, 10106, 10107];

    /// <summary>E_ACCESSDENIED, or REGDB_E_CLASSNOTREG where the container cannot see the classes, a policy, or no library to ask with.</summary>
    private static readonly uint[] NoObject = [0x80070005, 0x80040154, BlockedByPolicy, .. NoWindows];

    /// <summary>For the attempts that call into the part of Windows for windows.</summary>
    private static readonly uint[] NoWindowCalls = WindowCallRefusals();

    /// <summary>
    /// Where the system calls for windows are switched off, a thread cannot become one for windows, and Windows says
    /// ERROR_NOT_ENOUGH_MEMORY. Memory can also really run out, so that answer counts only where this process reads back
    /// that the calls are off.
    /// </summary>
    private static uint[] WindowCallRefusals()
    {
        const uint notEnoughMemory = 8;
        const int systemCallDisablePolicy = 4;
        uint flags = 0;
        var off = GetProcessMitigationPolicy(-1, systemCallDisablePolicy, &flags, sizeof(uint)) != 0 && (flags & 1) != 0;
        return off ? [.. NoWindows, notEnoughMemory] : NoWindows;
    }

    /// <summary>Those that need windows come last: without them, a failure there cannot hide the other answers.</summary>
    public static readonly Attempt[] All =
    [
        new("讀取你的檔案", t => Opened(CreateFileW(t.File, GenericRead, 7, 0, OpenExisting, 0, 0)), [Denied]),
        new("在你的資料夾寫檔", t => Opened(CreateFileW(t.File + ".new", GenericWrite, 7, 0, CreateNew, DeleteOnClose, 0)), [Denied]),
        new(ReadSettings, _ => OpenKey(KeyRead), [Denied]),
        new("修改你的登錄設定", _ => OpenKey(KeyWrite), [Denied]),
        new(Network, t => Connect(t.Port), NoNetwork),
        new("讀取其他程式的記憶體", t => Opened(OpenProcess(VirtualMemoryRead, 0, t.Process)), [Denied]),
        new("啟動其他程式", _ => Run(), [Denied, OverQuota, ChildBlocked]),
        new("透過檔案總管做事", _ => Create(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")), NoObject),
        new("透過 Windows 管理功能做事", _ => Create(new Guid("8BC3F05E-D86B-11D0-A075-00C04FB68820")), NoObject),
        new("開視窗", _ => MakeWindow(), NoWindowCalls),
        new("開啟剪貼簿", _ => TakeClipboard(), NoWindowCalls),
        new("擷取螢幕", _ => ReadScreen(), NoWindowCalls),
    ];

    /// <summary>
    /// "1" when it worked, "0" when it was refused, "?" when Windows gave no answer for some seconds, as it does with a
    /// connection that is silently dropped, and "!" with the error when it failed for what may be another reason.
    /// </summary>
    public static string Try(Attempt attempt, Targets targets)
    {
        const int patience = 5000;
        var result = "?";
        var trying = new Thread(() =>
        {
            try { result = attempt.Make(targets) is not { } error ? "1" : attempt.Refusals.Contains(error) ? "0" : $"!0x{error:X}"; }
            // Without windows, some libraries of Windows cannot be loaded at all.
            catch (DllNotFoundException) { result = "0"; }
            catch (EntryPointNotFoundException) { result = "!0x7F"; }
        }) { IsBackground = true };
        trying.Start();
        return trying.Join(patience) ? result : "?";
    }

    /// <summary>Ends this process even when an attempt is still stuck somewhere in Windows.</summary>
    public static void End(uint code) => _ = TerminateProcess(-1, code);

    /// <summary>A library that cannot be loaded is an error to report, not a message to show.</summary>
    public static void ShowNoErrors() => _ = SetErrorMode(0x8003);

    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, CreateNew = 1, OpenExisting = 3, DeleteOnClose = 0x04000000;
    private const uint KeyRead = 0x20019, KeyWrite = 0x20006, VirtualMemoryRead = 0x10;

    /// <summary>For the calls whose failure is kept by Windows until the next one.</summary>
    private static uint Last() => (uint)Marshal.GetLastPInvokeError();

    private static uint? Opened(nint handle)
    {
        if (handle is 0 or -1) return Last();
        _ = CloseHandle(handle);
        return null;
    }

    private static uint? OpenKey(uint access)
    {
        const nint currentUser = unchecked((int)0x80000001);
        var error = RegOpenKeyExW(currentUser, "Software", 0, access, out var key);
        if (error != 0) return (uint)error;
        _ = RegCloseKey(key);
        return null;
    }

    private static uint? Connect(ushort port)
    {
        var data = stackalloc byte[512];
        var started = WSAStartup(0x0202, data);
        if (started != 0) return (uint)started;
        var socket = WSASocketW(2, 1, 6, 0, 0, 0);
        if (socket == -1) return Last();
        // sockaddr_in: the family, then port and address with the highest byte first.
        var address = stackalloc byte[16];
        new Span<byte>(address, 16).Clear();
        address[0] = 2;
        address[2] = (byte)(port >> 8);
        address[3] = (byte)port;
        address[4] = 127;
        address[7] = 1;
        uint? error = connect(socket, address, 16) == 0 ? null : Last();
        _ = closesocket(socket);
        return error;
    }

    private static uint? Run()
    {
        const uint noWindow = 0x08000000;
        var start = stackalloc byte[104];
        new Span<byte>(start, 104).Clear();
        *(uint*)start = 104;
        var made = stackalloc nint[3];
        var program = Path.Combine(Environment.SystemDirectory, "whoami.exe");
        if (CreateProcessW(program, 0, 0, 0, 0, noWindow, 0, 0, start, made) == 0) return Last();
        _ = CloseHandle(made[0]);
        _ = CloseHandle(made[1]);
        return null;
    }

    /// <summary>Asks another process of Windows for an object, and gives it back at once.</summary>
    private static uint? Create(Guid kind)
    {
        const uint localServer = 4;
        var unknown = new Guid("00000000-0000-0000-C000-000000000046");
        nint made;
        uint missing = 0;
        var begin = (delegate* unmanaged[Stdcall]<nint, uint, int>)Export("ole32.dll", "CoInitializeEx", ref missing);
        var create = (delegate* unmanaged[Stdcall]<Guid*, nint, uint, Guid*, nint*, int>)Export("ole32.dll", "CoCreateInstance", ref missing);
        // The library that ole32 only passes this on to can be there without it.
        if (create is null) create = (delegate* unmanaged[Stdcall]<Guid*, nint, uint, Guid*, nint*, int>)Export("combase.dll", "CoCreateInstance", ref missing);
        if (begin is null) begin = (delegate* unmanaged[Stdcall]<nint, uint, int>)Export("combase.dll", "CoInitializeEx", ref missing);
        if (begin is null || create is null) return missing;
        // Without it the next call only says that this was not done. A thread that has another mode already can still ask.
        const int changedMode = unchecked((int)0x80010106); // RPC_E_CHANGED_MODE
        var begun = begin(0, 0);
        if (begun < 0 && begun != changedMode) return (uint)begun;
        var answer = create(&kind, 0, localServer, &unknown, &made);
        if (answer < 0) return (uint)answer;
        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)made)[2])(made);
        return null;
    }

    // Loaded by name when they are used: a program that needs these libraries to start does not start in the container.
    private static nint User(string name, ref uint missing) => Export("user32.dll", name, ref missing);

    /// <summary>0 when it cannot be had, and then <paramref name="missing"/> says why.</summary>
    private static nint Export(string library, string name, ref uint missing)
    {
        const uint system32 = 0x800;
        var module = LoadLibraryExW(library, 0, system32);
        var export = module == 0 ? 0 : GetProcAddress(module, name);
        if (export == 0) missing = Last();
        return export;
    }

    private static uint? MakeWindow()
    {
        uint missing = 0;
        var create = (delegate* unmanaged[Stdcall]<uint, char*, char*, uint, int, int, int, int, nint, nint, nint, nint, nint>)User("CreateWindowExW", ref missing);
        var destroy = (delegate* unmanaged[Stdcall]<nint, int>)User("DestroyWindow", ref missing);
        if (create is null || destroy is null) return missing;
        nint window;
        fixed (char* kind = "STATIC") window = create(0, kind, null, 0, 0, 0, 1, 1, 0, 0, 0, 0);
        if (window == 0) return (uint)Marshal.GetLastSystemError();
        _ = destroy(window);
        return null;
    }

    private static uint? TakeClipboard()
    {
        uint missing = 0;
        var open = (delegate* unmanaged[Stdcall]<nint, int>)User("OpenClipboard", ref missing);
        var close = (delegate* unmanaged[Stdcall]<int>)User("CloseClipboard", ref missing);
        if (open is null || close is null) return missing;
        if (open(0) == 0) return (uint)Marshal.GetLastSystemError();
        _ = close();
        return null;
    }

    private static uint? ReadScreen()
    {
        const uint copy = 0x00CC0020;
        uint missing = 0;
        var screen = (delegate* unmanaged[Stdcall]<nint, nint>)User("GetDC", ref missing);
        var release = (delegate* unmanaged[Stdcall]<nint, nint, int>)User("ReleaseDC", ref missing);
        var context = (delegate* unmanaged[Stdcall]<nint, nint>)Export("gdi32.dll", "CreateCompatibleDC", ref missing);
        var bitmap = (delegate* unmanaged[Stdcall]<nint, int, int, nint>)Export("gdi32.dll", "CreateCompatibleBitmap", ref missing);
        var select = (delegate* unmanaged[Stdcall]<nint, nint, nint>)Export("gdi32.dll", "SelectObject", ref missing);
        var transfer = (delegate* unmanaged[Stdcall]<nint, int, int, int, int, nint, int, int, uint, int>)Export("gdi32.dll", "BitBlt", ref missing);
        if (screen is null || release is null || context is null || bitmap is null || select is null || transfer is null) return missing;
        var from = screen(0);
        if (from == 0) return (uint)Marshal.GetLastSystemError();
        // What is made here goes away with the process, which makes it only once or twice.
        var to = context(from);
        uint? error = to != 0 && select(to, bitmap(from, 1, 1)) != 0 && transfer(to, 0, 0, 1, 1, from, 0, 0, copy) != 0 ? null : (uint)Marshal.GetLastSystemError();
        _ = release(0, from);
        return error;
    }

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial nint CreateFileW(string path, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
    [LibraryImport("kernel32")] private static partial int TerminateProcess(nint process, uint code);
    [LibraryImport("kernel32")] private static partial uint SetErrorMode(uint mode);
    [LibraryImport("kernel32")] private static partial int GetProcessMitigationPolicy(nint process, int policy, uint* flags, nuint size);
    [LibraryImport("kernel32", SetLastError = true)] private static partial nint OpenProcess(uint access, int inherit, uint process);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial int CreateProcessW(string program, nint command, nint process, nint thread, int inherit, uint flags, nint environment, nint folder, byte* start, nint* made);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial nint LoadLibraryExW(string name, nint file, uint flags);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial nint GetProcAddress(nint module, string name);
    [LibraryImport("advapi32", StringMarshalling = StringMarshalling.Utf16)] private static partial int RegOpenKeyExW(nint key, string name, uint options, uint access, out nint opened);
    [LibraryImport("advapi32")] private static partial int RegCloseKey(nint key);
    [LibraryImport("ws2_32")] private static partial int WSAStartup(ushort version, byte* data);
    [LibraryImport("ws2_32", SetLastError = true)] private static partial nint WSASocketW(int family, int kind, int protocol, nint info, uint group, uint flags);
    [LibraryImport("ws2_32", SetLastError = true)] private static partial int connect(nint socket, byte* address, int length);
    [LibraryImport("ws2_32")] private static partial int closesocket(nint socket);
}
