using Fast.Ocr;

// The pictures of one document in, their text out, as in SPEC.md. The networks are next to this program.
try
{
    using var input = Console.OpenStandardInput();
    using var output = Console.OpenStandardOutput();
    using var reader = new PageReader(AppContext.BaseDirectory);
    return Conversation.Go(reader, input, output) ? 0 : 2;
}
// Otherwise Windows would try to write a report, which can take for ever in the container.
catch (System.ComponentModel.Win32Exception error)
{
    // Temporary package diagnosis: a bit for each readable file, plus the native error number.
    var readable = 0;
    foreach (var name in new[] { "onnxruntime.dll", "PP-OCRv6_det_small.onnx", "PP-OCRv6_rec_small.onnx" })
    {
        readable <<= 1;
        try
        {
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, name));
            if (file.ReadByte() >= 0) readable |= 1;
        }
        catch (Exception) { }
    }
    return 0x10000000 | (readable << 16) | (error.NativeErrorCode & 0xffff);
}
catch (Exception) { return 3; }
