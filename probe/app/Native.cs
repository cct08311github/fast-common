using System.Runtime.InteropServices;

namespace Fast.Probe;

/// <summary>The few questions of the window to Windows. Contents are never kept: not of the clipboard, not of the screen.</summary>
internal static unsafe partial class Native
{
    public const uint HotkeyPressed = 0x0312, ClipboardChanged = 0x031D;

    /// <summary>Ctrl+Alt+Space for all of Windows. 0, or the error number.</summary>
    public static int TakeHotkey(nint window)
    {
        const uint altControlOnce = 0x1 | 0x2 | 0x4000, space = 0x20;
        return RegisterHotKey(window, 1, altControlOnce, space) != 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    public static bool WatchClipboard(nint window) => AddClipboardFormatListener(window) != 0;

    /// <summary>Whether another program has put text there and this one could read it.</summary>
    public static (bool FromOther, bool Readable) LookAtClipboard(nint window)
    {
        const uint unicodeText = 13;
        _ = GetWindowThreadProcessId(GetClipboardOwner(), out var owner);
        if (owner == (uint)Environment.ProcessId) return (false, false);
        if (OpenClipboard(window) == 0) return (true, false);
        var readable = GetClipboardData(unicodeText) != 0;
        _ = CloseClipboard();
        return (true, readable);
    }

    /// <summary>What is in front: whether it covers its screen without a title bar, and whether it is the remote desktop of Windows.</summary>
    public static (bool Covers, bool Remote) Foreground()
    {
        var window = GetForegroundWindow();
        const uint nearest = 2;
        var screen = new ScreenInfo { Size = (uint)sizeof(ScreenInfo) };
        if (window == 0 || GetWindowRect(window, out var place) == 0 || GetMonitorInfoW(MonitorFromWindow(window, nearest), &screen) == 0) return (false, false);
        var all = screen.All;
        // A window that is only maximized covers the screen too when the taskbar is hidden, but keeps its title bar.
        const int style = -16, caption = 0x00C00000;
        var covers = place.Left <= all.Left && place.Top <= all.Top && place.Right >= all.Right && place.Bottom >= all.Bottom
            && (GetWindowLongW(window, style) & caption) != caption;
        var name = stackalloc char[64];
        var length = GetClassNameW(window, name, 64);
        return (covers, new ReadOnlySpan<char>(name, length).StartsWith("TscShell"));
    }

    /// <summary>Shrinks the whole desktop to a few points and says whether they differ. Null when Windows refuses.</summary>
    public static bool? DesktopHasContent()
    {
        const int width = 64, height = 36, left = 76, top = 77, wide = 78, high = 79;
        const uint copy = 0x00CC0020;
        var points = stackalloc uint[width * height];
        var header = stackalloc int[11];
        new Span<int>(header, 11).Clear();
        (header[0], header[1], header[2], header[3]) = (40, width, -height, 1 | (32 << 16));
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var picture = CreateCompatibleBitmap(screen, width, height);
        var before = SelectObject(memory, picture);
        const int average = 4;
        _ = SetStretchBltMode(memory, average);
        var done = StretchBlt(memory, 0, 0, width, height, screen, GetSystemMetrics(left), GetSystemMetrics(top), GetSystemMetrics(wide), GetSystemMetrics(high), copy) != 0;
        _ = SelectObject(memory, before);
        done = done && GetDIBits(memory, picture, 0, height, points, header, 0) == height;
        _ = DeleteObject(picture);
        _ = DeleteDC(memory);
        _ = ReleaseDC(0, screen);
        return done ? new ReadOnlySpan<uint>(points, width * height).ContainsAnyExcept(points[0]) : null;
    }

    public static int Screens => GetSystemMetrics(80);

    public static bool IsOnServer(string folder) => folder.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(folder).DriveType == DriveType.Network;

    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)] private struct ScreenInfo { public uint Size; public Area All, Free; public uint Flags; }

    [LibraryImport("user32", SetLastError = true)] private static partial int RegisterHotKey(nint window, int id, uint with, uint key);
    [LibraryImport("user32")] private static partial int AddClipboardFormatListener(nint window);
    [LibraryImport("user32")] private static partial nint GetClipboardOwner();
    [LibraryImport("user32")] private static partial int OpenClipboard(nint window);
    [LibraryImport("user32")] private static partial nint GetClipboardData(uint kind);
    [LibraryImport("user32")] private static partial int CloseClipboard();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out uint process);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial int GetWindowRect(nint window, out Area place);
    [LibraryImport("user32")] private static partial int GetWindowLongW(nint window, int which);
    [LibraryImport("user32")] private static partial nint MonitorFromWindow(nint window, uint otherwise);
    [LibraryImport("user32")] private static partial int GetMonitorInfoW(nint monitor, ScreenInfo* information);
    [LibraryImport("user32")] private static partial int GetClassNameW(nint window, char* name, int room);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int which);
    [LibraryImport("user32")] private static partial nint GetDC(nint window);
    [LibraryImport("user32")] private static partial int ReleaseDC(nint window, nint context);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint context);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleBitmap(nint context, int width, int height);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint context, nint thing);
    [LibraryImport("gdi32")] private static partial int SetStretchBltMode(nint context, int mode);
    [LibraryImport("gdi32")] private static partial int StretchBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int fromWidth, int fromHeight, uint how);
    [LibraryImport("gdi32")] private static partial int GetDIBits(nint context, nint bitmap, uint first, uint count, void* points, void* header, uint kind);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint thing);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint context);
}
