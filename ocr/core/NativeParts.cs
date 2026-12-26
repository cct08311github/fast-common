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
    private const string Library = "onnxruntime.dll";
    private static readonly string[] InOrder = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll"];
    private static readonly Lock Gate = new();
    private static bool _ready;
    internal static int Stage { get; private set; }

    [LibraryImport("kernel32", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadLibraryEx(string path, nint file, DllImportSearchPath flags);

    // Limited to the remaining system imports of the Windows x64 release.
    internal static int CheckImports()
    {
        string[] system = [
            "kernel32", "advapi32", "api-ms-win-core-path-l1-1-0",
            "api-ms-win-crt-heap-l1-1-0", "api-ms-win-crt-runtime-l1-1-0", "api-ms-win-crt-math-l1-1-0",
            "api-ms-win-crt-stdio-l1-1-0", "api-ms-win-crt-convert-l1-1-0", "api-ms-win-crt-string-l1-1-0",
            "api-ms-win-crt-locale-l1-1-0", "api-ms-win-crt-time-l1-1-0", "api-ms-win-crt-filesystem-l1-1-0",
            "api-ms-win-crt-environment-l1-1-0"
        ];
        for (var i = 0; i < system.Length; i++)
        {
            var handle = LoadLibraryEx(system[i] + ".dll", 0, DllImportSearchPath.System32);
            if (handle == 0) return i + 1;
            NativeLibrary.Free(handle);
        }
        return 0;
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
