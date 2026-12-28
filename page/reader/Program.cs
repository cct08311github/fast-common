using Fast.Page;

try
{
    using var input = Console.OpenStandardInput();
    using var output = new BufferedStream(Console.OpenStandardOutput(), 64 * 1024);
    new Session(input, output).Run();
    return 0;
}
// Otherwise Windows would try to write a report, which can take for ever in the container.
catch (Exception) { return 3; }
