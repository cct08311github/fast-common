using System.Buffers.Binary;

namespace Fast.Ocr;

/// <summary>Reads pictures from a stream and writes the answers, as in SPEC.md.</summary>
internal static class Conversation
{
    /// <summary>Returns whether the input ended where a picture ends.</summary>
    public static bool Go(PageReader reader, Stream input, Stream output)
    {
        Say([]);
        var head = new byte[OcrFormat.PictureHead];
        // Kept from picture to picture: the pages of a document are mostly of one size.
        byte[] pixels = [];
        while (true)
        {
            var got = input.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (got < head.Length) return got == 0;
            var (width, height) = (BinaryPrimitives.ReadUInt32LittleEndian(head), BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)));
            if (!OcrFormat.Allows(width, height)) return false;
            var length = (int)(width * height * 4);
            if (pixels.Length < length) pixels = GC.AllocateUninitializedArray<byte>(length);
            if (input.ReadAtLeast(pixels.AsSpan(0, length), length, throwOnEndOfStream: false) < length) return false;
            Say(reader.Read(new Picture(pixels, (int)width, (int)height)));
        }

        void Say(IReadOnlyList<ReadLine> lines)
        {
            output.Write(OcrFormat.Write(lines));
            output.Flush();
        }
    }
}
