using System.Buffers.Binary;

namespace Fast.Protocol;

/// <summary>Whole texts with their length in front (section 1).</summary>
internal static class PipeText
{
    public static async Task Send(this Stream pipe, byte[] text, CancellationToken stop)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, text.Length);
        await pipe.WriteAsync(length, stop);
        await pipe.WriteAsync(text, stop);
    }

    /// <summary>Null when the other end says more than <paramref name="most"/>. Nothing has been reserved for it then.</summary>
    /// <param name="check">Made after the length has been read and before any of the text is; it throws to refuse.</param>
    public static async Task<byte[]?> Receive(this Stream pipe, int most, CancellationToken stop, Action? check = null)
    {
        var length = new byte[4];
        await pipe.ReadExactlyAsync(length, stop);
        var left = BinaryPrimitives.ReadUInt32LittleEndian(length);
        check?.Invoke();
        return left > most ? null : await pipe.Collect((int)left, stop);
    }

    /// <summary>Memory is only reserved as bytes arrive.</summary>
    private static async Task<byte[]> Collect(this Stream pipe, int length, CancellationToken stop)
    {
        var text = new MemoryStream();
        var part = new byte[Math.Min(length, 64 * 1024)];
        while (text.Length < length)
        {
            var count = (int)Math.Min(part.Length, length - text.Length);
            await pipe.ReadExactlyAsync(part.AsMemory(0, count), stop);
            text.Write(part, 0, count);
        }
        return text.ToArray();
    }

    /// <summary>Everything up to the end. Null when it is more than <paramref name="most"/>.</summary>
    public static async Task<byte[]?> ReceiveAll(this Stream pipe, int most, CancellationToken stop)
    {
        var text = new MemoryStream();
        var part = new byte[64 * 1024];
        while (await pipe.ReadAsync(part, stop) is > 0 and var count)
        {
            if (text.Length + count > most) return null;
            text.Write(part, 0, count);
        }
        return text.ToArray();
    }
}
