using System.Buffers.Binary;

namespace Fast.Read;

/// <summary>Reads one document from a stream and writes the answer of SPEC.md.</summary>
internal static class Document
{
    private const int HeadLength = 8;

    /// <summary>Returns whether the input followed section 1. What is wrong with the document itself stands in the answer.</summary>
    public static bool Read(Stream input, Stream output)
    {
        Span<byte> head = stackalloc byte[HeadLength];
        var ready = new Answer(output, Limits.ToShow);
        ready.Ready();
        output.Flush();
        if (input.ReadAtLeast(head, HeadLength, throwOnEndOfStream: false) < HeadLength) return false;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        if (head[0] != 1 || head[1] is not (1 or 2) || head[2] > 5 || head[3] != 0) return false;
        var answer = new Answer(output, head[1] == (byte)Purpose.OnlyCells ? Limits.OnlyCells : Limits.ToShow);
        if (length > Limits.Document)
        {
            Refuse(answer, Refusal.TooLarge);
            return true;
        }
        var file = GC.AllocateUninitializedArray<byte>((int)length);
        if (input.ReadAtLeast(file, file.Length, throwOnEndOfStream: false) < file.Length || input.ReadByte() >= 0) return false;
        Read(file, head[1] == (byte)Purpose.OnlyCells, (TextEncoding)head[2], answer);
        return true;
    }

    private static void Refuse(Answer answer, Refusal reason)
    {
        answer.Refused(reason);
        answer.End(false, 0);
    }

    private static void Read(byte[] file, bool onlyCells, TextEncoding encoding, Answer answer)
    {
        var reached = Reached.None;
        try
        {
            if (Package.HasSign(file)) reached = ReadOffice(new(file, onlyCells ? Limits.OnlyCells : Limits.ToShow), onlyCells, answer);
            else if (file.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])) throw new RefusedException(Refusal.Locked);
            else if (onlyCells) throw new RefusedException(Refusal.Unknown);
            else PlainText.Read(file, encoding, answer);
        }
        catch (ReachedException e) { reached |= e.Limit; }
        catch (RefusedException e)
        {
            Refuse(answer, e.Reason);
            return;
        }
        reached |= answer.Reached;
        answer.End(reached == Reached.None, reached);
    }

    private static Reached ReadOffice(Package package, bool onlyCells, Answer answer)
    {
        var limits = onlyCells ? Limits.OnlyCells : Limits.ToShow;
        var main = Links.Of(package, "", limits).Inside(package, "officeDocument").Select(l => l.Part).FirstOrDefault() ?? throw new RefusedException(Refusal.Unknown);
        var reached = Reached.None;
        // The kind stands in the name of the folder in every file that Office writes; the root element is checked by each reader.
        switch (main.Split('/')[0].ToLowerInvariant())
        {
            case "xl":
                var sheets = new SheetReader(package, limits, answer);
                sheets.Read(main);
                reached = sheets.Reached;
                if (!onlyCells) sheets.ReadConnections(main);
                break;
            case "word" when !onlyCells:
                answer.Document(DocumentKind.Word);
                new WordReader(package, limits, answer).Read(main);
                break;
            case "ppt" when !onlyCells:
                answer.Document(DocumentKind.Slides);
                new SlideReader(package, limits, answer).Read(main);
                break;
            default: throw new RefusedException(Refusal.Unknown);
        }
        if (onlyCells) return reached;
        foreach (var name in package.Names.Where(n => n.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
            foreach (var (kind, target) in Links.OutsideOf(package, name, limits)) answer.Note(NoteKind.Outside, $"{kind}: {target}");
        foreach (var (name, read, size, hash) in package.Parts())
        {
            answer.Part(name, read, size, hash);
            if (name.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)) answer.Note(NoteKind.Macros, name);
            else if (name.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase)) answer.Note(NoteKind.Embedded, name);
        }
        return reached;
    }
}
