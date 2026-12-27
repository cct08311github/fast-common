using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Fast.Page;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FileAccessStruct
{
    public CULong Length;
    public delegate* unmanaged[Cdecl]<void*, CULong, byte*, CULong, int> GetBlock;
    public void* Param;
}

/// <summary>FPDF_SYSFONTINFO. What is not set, PDFium does without.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FontInfoStruct
{
    public int Version;
    public void* Release, EnumFonts;
    public delegate* unmanaged[Cdecl]<void*, int, int, int, int, byte*, int*, void*> MapFont;
    public void* GetFont;
    public delegate* unmanaged[Cdecl]<void*, void*, uint, byte*, CULong, CULong> GetFontData;
    public void* GetFaceName, GetFontCharset;
    public delegate* unmanaged[Cdecl]<void*, void*, void> DeleteFont;
}

/// <summary>IFSDK_PAUSE.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PauseStruct
{
    public int Version;
    public delegate* unmanaged[Cdecl]<PauseStruct*, int> NeedToPauseNow;
    public void* User;
}

internal static unsafe partial class Pdfium
{
    private const string Lib = "pdfium";
    public const int Annotations = 1, Bgrx = 3, Paused = 1, Drawn = 2;

    /// <summary>
    /// gdi32.dll and user32.dll in the folder of this program stand in for those of Windows, which do not load here; see
    /// without-windows. What is loaded already is taken for the libraries that PDFium asks for by name.
    /// </summary>
    public static void Load()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = AppContext.BaseDirectory;
        foreach (var name in (string[])["gdi32.dll", "user32.dll"]) NativeLibrary.Load(Path.Combine(folder, name));
        var library = NativeLibrary.Load(Path.Combine(folder, "pdfium.dll"));
        NativeLibrary.SetDllImportResolver(typeof(Pdfium).Assembly, (name, _, _) => name == Lib ? library : 0);
    }

    [LibraryImport(Lib)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Lib)] public static partial void FPDF_SetSystemFontInfo(FontInfoStruct* fonts);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetLastError();
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint FPDF_LoadCustomDocument(FileAccessStruct* access, string? password);
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageSizeByIndexF(nint document, int index, float* size);
    [LibraryImport(Lib)] public static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* pixels, int stride);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(nint bitmap);
    [LibraryImport(Lib)] public static partial int FPDF_RenderPageBitmap_Start(nint bitmap, nint page, int x, int y, int width, int height, int turns, int flags, PauseStruct* pause);
    [LibraryImport(Lib)] public static partial void FPDF_RenderPage_Close(nint page);
}
