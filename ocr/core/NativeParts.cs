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

    // Check the ordinary Win32 imports in the pinned x64 package after a load error. No functions are called.
    internal static int CheckImports()
    {
        (string, string)[] imports = [
            ("kernel32.dll",
                "GetCurrentProcessorNumber GetCurrentThreadId GetCurrentProcessId CreateDirectoryW " +
                "GetModuleFileNameA FindFirstFileW HeapFree SetLastError CreateEventExW FindNextFileW " +
                "GetCurrentProcess GetModuleHandleExW RemoveDirectoryW GetFinalPathNameByHandleW " +
                "GetModuleFileNameW FindClose WaitForSingleObject GetFileAttributesW CreateFile2 " +
                "UnmapViewOfFile GetModuleHandleA Sleep GetFileInformationByHandle FormatMessageW " +
                "GetFileAttributesA GetLogicalProcessorInformationEx OutputDebugStringW GetCurrentThread " +
                "DeleteFileW GetSystemInfo CancelIoEx HeapAlloc GetOverlappedResult SetThreadGroupAffinity " +
                "GetProcAddress SetFilePointerEx GetProcessHeap GetModuleHandleW FreeLibrary " +
                "CreateDirectoryA GetEnvironmentVariableA DebugBreak CreateFileMappingW MapViewOfFile " +
                "LoadLibraryExW IsDebuggerPresent GetCommandLineW GetEnvironmentVariableW LocalFree " +
                "GlobalMemoryStatusEx LoadLibraryW CreateSemaphoreExW ReleaseSemaphore " +
                "GetProcessMitigationPolicy ReleaseMutex WaitForSingleObjectEx OpenSemaphoreW CreateMutexExW " +
                "QueryPerformanceCounter GetSystemTimePreciseAsFileTime GetFileInformationByHandleEx " +
                "CreateFileW InitializeSRWLock ReleaseSRWLockExclusive AcquireSRWLockExclusive " +
                "InitializeConditionVariable WakeConditionVariable SleepConditionVariableSRW " +
                "RtlCaptureStackBackTrace VirtualAlloc GetLogicalProcessorInformation " +
                "GetMaximumProcessorGroupCount GetMaximumProcessorCount GetStdHandle WriteFile " +
                "OutputDebugStringA VirtualQuery GetFileType CloseHandle GetFileSizeEx ReadFile " +
                "VerifyVersionInfoW VerSetConditionMask MultiByteToWideChar GetLastError FormatMessageA " +
                "WideCharToMultiByte FindFirstFileExW GetFileAttributesExW GetFullPathNameW AreFileApisANSI " +
                "InitOnceComplete InitOnceBeginInitialize ReleaseSRWLockShared AcquireSRWLockShared " +
                "WakeAllConditionVariable RtlCaptureContext RtlLookupFunctionEntry RtlVirtualUnwind " +
                "UnhandledExceptionFilter SetUnhandledExceptionFilter TerminateProcess " +
                "IsProcessorFeaturePresent GetSystemTimeAsFileTime InitializeSListHead RaiseException " +
                "VirtualProtect GetLocaleInfoEx LoadLibraryExA"),
            ("advapi32.dll",
                "RegQueryValueExW RegCloseKey CloseServiceHandle RegQueryValueExA OpenSCManagerW " +
                "EnumServicesStatusExW RegOpenKeyExA EventWriteTransfer EventRegister EventSetInformation " +
                "EventUnregister"),
            ("dbghelp.dll",
                "SymFromAddr ImageDirectoryEntryToData"),
            ("setupapi.dll",
                "SetupDiDestroyDeviceInfoList SetupDiGetClassDevsA SetupDiOpenDevRegKey " +
                "SetupDiEnumDeviceInfo SetupDiGetDeviceRegistryPropertyW"),
            ("dxgi.dll",
                "CreateDXGIFactory2"),
        ];
        var index = 0;
        foreach (var (name, functions) in imports)
        {
            var handle = LoadLibraryEx(name, 0, DllImportSearchPath.System32);
            if (handle == 0) return 255;
            foreach (var function in functions.Split(' '))
            {
                index++;
                if (!NativeLibrary.TryGetExport(handle, function, out _)) return index;
            }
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
