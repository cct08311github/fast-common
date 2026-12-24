using System.Text;

namespace Fast.Probe;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        // For the automatic checks: only the first part, written to a file. 0 when at least one kind of container holds.
        if (args is ["--isolation", var output])
        {
            var (results, notShown) = IsolationCheck.Run().GetAwaiter().GetResult();
            var lines = results.Select(IsolationCheck.Describe).Append($"對照組做不到：{string.Join("、", notShown)}");
            File.WriteAllLines(output, lines, Encoding.UTF8);
            return results.Any(r => r.Holds) ? 0 : 3;
        }
        return 1;
    }
}
