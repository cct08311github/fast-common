using System.Runtime.Versioning;
using Fast.Sandbox;

namespace Fast.Ocr;

/// <summary>FastOcr in its container, for the pictures of one document. Everything it says is checked.</summary>
[SupportedOSPlatform("windows")]
public sealed class PictureReader : IDisposable
{
    private const long Memory = 2L << 30;
    private static readonly TimeSpan ToStart = TimeSpan.FromSeconds(30);

    private readonly Isolated _program;

    private PictureReader(Isolated program) => _program = program;

    /// <summary>Loads the networks, which takes a moment. Null when the reader did not get ready.</summary>
    /// <param name="folder">Has FastOcr.exe and what belongs to it, on this computer.</param>
    /// <param name="container">With the name of the calling program in it, because one reader at a time runs in a container.</param>
    /// <exception cref="IsolationException">The container cannot be had, and so nothing was started.</exception>
    public static async Task<PictureReader?> Start(string folder, string container, ContainerKind kind, CancellationToken stop = default)
    {
        var program = await Task.Run(() => Isolated.Start(Path.Combine(folder, "FastOcr.exe"), container, kind, Memory, folder), stop).ConfigureAwait(false);
        var reader = new PictureReader(program);
        try
        {
            if (await reader.Ask([], 1, 1, ToStart, stop).ConfigureAwait(false) is { Count: 0 }) return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
        reader.Dispose();
        return null;
    }

    /// <summary>
    /// The lines in reading order. Null when there was no right answer in time; this reader is of no more use then, and
    /// the document may be a harmful one.
    /// One call at a time: the calls share the two pipes, and questions or answers of two would mix.
    /// </summary>
    /// <param name="pixels">Blue, green, red and one byte that is ignored, row by row.</param>
    public Task<IReadOnlyList<ReadLine>?> Read(ReadOnlyMemory<byte> pixels, int width, int height, TimeSpan limit, CancellationToken stop = default)
    {
        var head = OcrFormat.Head(width, height);
        if (pixels.Length != (long)width * height * 4) throw new ArgumentException($"{pixels.Length} bytes for {width} × {height}", nameof(pixels));
        return Ask([head, pixels], width, height, limit, stop);
    }

    private async Task<IReadOnlyList<ReadLine>?> Ask(ReadOnlyMemory<byte>[] question, int width, int height, TimeSpan limit, CancellationToken stop)
    {
        if (await _program.Ask(question, OcrFormat.LongestAnswer, limit, stop).ConfigureAwait(false) is not { } answer) return null;
        try { return OcrFormat.Read(answer, width, height); }
        catch (WrongOcrAnswerException)
        {
            _program.Dispose();
            return null;
        }
    }

    public void Dispose() => _program.Dispose();
}
