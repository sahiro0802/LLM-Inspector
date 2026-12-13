using System.Diagnostics;
using Avalonia;

namespace LlmInspector.App;

internal static class Program
{
    public static Stopwatch StartupStopwatch { get; } = Stopwatch.StartNew();

    [STAThread]
    public static void Main(string[] args)
    {
        _ = StartupStopwatch;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--capture-screenshots", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                App.ScreenshotOutputDirectory = args[++i];
            }
            else if (args[i].Equals("--benchmark-gui", StringComparison.OrdinalIgnoreCase) && i + 2 < args.Length)
            {
                if (int.TryParse(args[i + 1], out int secs))
                {
                    App.BenchmarkGuiSeconds = Math.Max(2, secs);
                    App.BenchmarkGuiOutputPath = args[i + 2];
                    i += 2;
                }
            }
            else if (args[i].Equals("--interval", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (int.TryParse(args[i + 1], out int ms))
                {
                    App.BenchmarkIntervalOverrideMs = ms;
                    i++;
                }
            }
            else if (args[i].Equals("--proxy", StringComparison.OrdinalIgnoreCase))
            {
                App.BenchmarkEnableProxy = true;
            }
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
