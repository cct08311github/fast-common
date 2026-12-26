using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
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

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle OpenFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", EntryPoint = "CreateFileMappingW", SetLastError = true)]
    private static partial SafeFileHandle Image(SafeFileHandle file, nint attributes, uint protection, uint high, uint low, nint name);

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        internal uint Size, Flags;
        internal nint Source;
        internal ushort Architecture, Language;
        internal nint Directory, Resource, Application, Module;
    }

    [LibraryImport("kernel32", EntryPoint = "CreateActCtxW", SetLastError = true)]
    private static partial nint Manifest(in Context context);

    [LibraryImport("kernel32")]
    private static partial void ReleaseActCtx(nint context);

    // After failure, test the packaged images and the embedded manifest. No image view or activation.
    internal static unsafe int CheckPackage()
    {
        var result = 0;
        foreach (var name in new[] { InOrder[0], Library })
        {
            using var file = OpenFile(Path.Combine(AppContext.BaseDirectory, name), 0xA0000000, 7, 0, 3, 0, 0);
            if (file.IsInvalid) return 0x50000000 | (Marshal.GetLastPInvokeError() & 65535);
            using var image = Image(file, 0, 0x01000002, 0, 0, 0); // SEC_IMAGE | PAGE_READONLY
            result = (result << 8) | (image.IsInvalid ? Marshal.GetLastPInvokeError() & 255 : 0);
        }
        fixed (char* path = Path.Combine(AppContext.BaseDirectory, Library))
        fixed (char* folder = AppContext.BaseDirectory)
        {
            var context = new Context { Size = (uint)sizeof(Context), Flags = 8 | 4, Source = (nint)path, Resource = 2, Directory = (nint)folder };
            var handle = Manifest(in context);
            if (handle == -1) return (result << 16) | (Marshal.GetLastPInvokeError() & 65535);
            ReleaseActCtx(handle);
        }
        return result << 16;
    }

    private static nint LoadPart(string folder, string name)
    {
        var path = Path.GetFullPath(Path.Combine(folder, name));
        var handle = LoadLibraryEx(path, 0, DllImportSearchPath.System32);
        if (handle != 0) return handle;
        var error = Marshal.GetLastPInvokeError();
        throw new System.ComponentModel.Win32Exception(error, name);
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
