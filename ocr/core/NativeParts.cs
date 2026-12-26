using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Fast.Ocr;

/// <summary>
/// Windows comes with an old onnxruntime.dll of its own, and its C++ runtime can be older than the one the new library
/// needs. So both are loaded from our folder by their full names, before anything asks for them by their short names.
/// </summary>
internal static partial class NativeParts
{
    private const string Library = "FastOcr.OnnxRuntime.dll";
    private static readonly string[] InOrder = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll"];
    private static readonly Lock Gate = new();
    private static bool _ready;
    internal static int Stage { get; private set; }

    [LibraryImport("kernel32", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadLibraryEx(string path, nint file, DllImportSearchPath flags);

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial Microsoft.Win32.SafeHandles.SafeFileHandle OpenFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    internal static bool CanReadAndExecute()
    {
        using var file = OpenFile(Path.Combine(AppContext.BaseDirectory, Library), 0xA0000000, 7, 0, 3, 0, 0);
        return !file.IsInvalid;
    }

    private static nint LoadPart(string folder, string name)
    {
        var path = Path.GetFullPath(Path.Combine(folder, name));
        var handle = LoadLibraryEx(path, 0, DllImportSearchPath.System32);
        if (handle != 0) return handle;
        var error = Marshal.GetLastPInvokeError();
        throw new System.ComponentModel.Win32Exception(error);
    }

    public static void Load(string folder)
    {
        lock (Gate)
        {
            if (_ready || !OperatingSystem.IsWindows()) return;
            Stage = 0x10;
            foreach (var name in InOrder)
            {
                Stage++;
                LoadPart(folder, name);
            }
            Stage = 0x20;
            foreach (var systemPart in new[] { "dbghelp.dll", "setupapi.dll", "dxgi.dll" })
            {
                Stage++;
                LoadPart(Environment.SystemDirectory, systemPart);
            }
            Stage = 0x30;
            var library = LoadPart(folder, Library);
            Stage = 0x31;
            AppContext.SetSwitch("Microsoft.ML.OnnxRuntime.DisableDllImportResolver", true);
            NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (string name, Assembly _, DllImportSearchPath? _) =>
                Path.GetFileNameWithoutExtension(name).Equals("onnxruntime", StringComparison.OrdinalIgnoreCase) ? library : 0);
            _ready = true;
        }
    }
}
