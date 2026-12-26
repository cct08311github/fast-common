using Fast.Ocr;
using System.Runtime.InteropServices;

// The pictures of one document in, their text out, as in SPEC.md. The networks are next to this program.
try
{
    using var input = Console.OpenStandardInput();
    using var output = Console.OpenStandardOutput();
    using var reader = new PageReader(AppContext.BaseDirectory);
    return Conversation.Go(reader, input, output) ? 0 : 2;
}
// Otherwise Windows would try to write a report, which can take for ever in the container.
catch (Exception error)
{
    // Temporary Windows test: only numbers, never data from the input, a path or a message.
    var cause = error.GetBaseException();
    var details = 0;
    if (NativeParts.Stage == 0x15 && OperatingSystem.IsWindows())
    {
        // Three system dependencies of the packaged inference library, checked only after a failed load.
        foreach (var dependency in new[] { "dbghelp.dll", "setupapi.dll", "dxgi.dll" })
        {
            details <<= 1;
            if (NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, dependency), out var handle))
                NativeLibrary.Free(handle);
            else details |= 1;
        }
    }
    if (cause is Microsoft.ML.OnnxRuntime.OnnxRuntimeException) details = 0x80;
    return (NativeParts.Stage << 24) | (details << 16) | (cause.HResult & 0xffff);
}
