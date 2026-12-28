using System.Text;
using Fast.Probe;

// Runs inside the container. The input is three lines: a file, a port, a process. The output has one line for each
// attempt, as Attempts.Try says, then "end".
Attempts.ShowNoErrors();
using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
if (input.ReadLine() is not { } file || !ushort.TryParse(input.ReadLine(), out var port) || !uint.TryParse(input.ReadLine(), out var process)) return 2;
var targets = new Attempts.Targets(file, port, process);
using var output = Console.OpenStandardOutput();
output.Write("ready\n"u8);
foreach (var attempt in Attempts.All) output.Write(Encoding.ASCII.GetBytes(Attempts.Try(attempt, targets) + "\n"));
output.Write("end\n"u8);
Attempts.End(0);
return 0;
