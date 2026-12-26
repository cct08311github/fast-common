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
catch (Exception) { return 3; }
