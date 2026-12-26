using Fast.Ocr;

// The pictures of one document in, their text out, as in SPEC.md. The networks are next to this program.
try
{
    using var input = Console.OpenStandardInput();
    using var output = Console.OpenStandardOutput();
    // Only the package has been granted for reading.
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);
    using var reader = new PageReader(AppContext.BaseDirectory);
    return Conversation.Go(reader, input, output) ? 0 : 2;
}
// Otherwise Windows would try to write a report, which can take for ever in the container.
catch (System.ComponentModel.Win32Exception error)
{
    if (error.Message != "onnxruntime.dll") return 0x10000000 | (error.NativeErrorCode & 0xffff);
    try
    {
        var result = NativeParts.CheckPackage();
        return result == 0 ? 0x20000000 | (error.NativeErrorCode & 0xffff) : result;
    }
    catch (Exception) { return 0x40000000; }
}
catch (Exception) { return 3; }
