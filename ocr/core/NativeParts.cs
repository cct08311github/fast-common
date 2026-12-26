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

    [LibraryImport("kernel32", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadLibraryEx(string path, nint file, DllImportSearchPath flags);

    private static nint LoadPart(string folder, string name)
    {
        var path = Path.GetFullPath(Path.Combine(folder, name));
        // Resolve the bundled C++ dependencies beside the packaged runtime, with no PATH or current directory search.
        var flags = DllImportSearchPath.System32;
        if (name == Library) flags |= DllImportSearchPath.UseDllDirectoryForDependencies;
        var handle = LoadLibraryEx(path, 0, flags);
        if (handle != 0) return handle;
        var error = Marshal.GetLastPInvokeError();
        throw new System.ComponentModel.Win32Exception(error);
    }

    public static void Load(string folder)
    {
        lock (Gate)
        {
            if (_ready || !OperatingSystem.IsWindows()) return;
            foreach (var name in InOrder) LoadPart(folder, name);
            var library = LoadPart(folder, Library);
            AppContext.SetSwitch("Microsoft.ML.OnnxRuntime.DisableDllImportResolver", true);
            NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (string name, Assembly _, DllImportSearchPath? _) =>
                Path.GetFileNameWithoutExtension(name).Equals("onnxruntime", StringComparison.OrdinalIgnoreCase) ? library : 0);
            _ready = true;
        }
    }
}
