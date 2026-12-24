using Fast.Read;

// One document in, one answer out, as in SPEC.md. The exit code is 0 only when the answer has been written to its end.
using var input = Console.OpenStandardInput();
using var output = new BufferedStream(Console.OpenStandardOutput(), 64 * 1024);
var understood = Document.Read(input, output);
output.Flush();
return understood ? 0 : 2;
