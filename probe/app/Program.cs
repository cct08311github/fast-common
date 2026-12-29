using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Fast.Probe;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        // What is tried outside the container loads libraries too: a failure must not wait for someone to close a message.
        Attempts.ShowNoErrors();
        switch (args)
        {
            // For the automatic checks: only the first part, written to a file. 0 when both kinds of container hold.
            case ["--isolation", var output]:
                var (results, notShown) = IsolationCheck.Run().GetAwaiter().GetResult();
                File.WriteAllLines(output, results.Select(IsolationCheck.Describe).Append($"對照組做不到：{string.Join("、", notShown)}"), Encoding.UTF8);
                return results.All(r => r.Holds) ? 0 : 3;
            // Started by the second part after consent. Does nothing else.
            case ["--raised"]:
                return Environment.IsPrivilegedProcess ? 0 : 3;
            // For the automatic checks: the window, which also keeps what it says in a file.
            case ["--report", var report]:
                return Window(report);
            default:
                return Window(null);
        }
    }

    private static int Window(string? report) =>
        AppBuilder.Configure(() => new App(report)).UsePlatformDetect().With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);

    private sealed class App(string? report) : Application
    {
        public override void Initialize()
        {
            Styles.Add(new FluentTheme());
            RequestedThemeVariant = ThemeVariant.Light;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (OperatingSystem.IsWindows() && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new ProbeWindow(report);
            base.OnFrameworkInitializationCompleted();
        }
    }
}
