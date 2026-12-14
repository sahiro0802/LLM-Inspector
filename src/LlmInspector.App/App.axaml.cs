using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using LlmInspector.App.ViewModels;
using LlmInspector.App.Views;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Localization;
using LlmInspector.Core.Models;
using LlmInspector.Core.Services;
using LlmInspector.Gpu.Nvidia;
using LlmInspector.Ollama;
using LlmInspector.Platform.Windows;

namespace LlmInspector.App;

public sealed class App : Application
{
    public static string? ScreenshotOutputDirectory { get; set; }
    public static int BenchmarkGuiSeconds { get; set; }
    public static string? BenchmarkGuiOutputPath { get; set; }
    public static int? BenchmarkIntervalOverrideMs { get; set; }
    public static bool BenchmarkEnableProxy { get; set; }

    private HardwareMonitorCoordinator? _hardwareCoordinator;
    private OllamaMonitorService? _ollamaMonitor;
    private OllamaInferenceProxy? _proxyService;
    private MainWindowViewModel? _mainViewModel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && OperatingSystem.IsWindows())
        {
            var cpuMonitor = new WindowsCpuMonitor();
            var memoryMonitor = new WindowsMemoryMonitor();
            var wddmGpuSupp = new WindowsWddmGpuProcessProvider();
            IGpuMonitor nvidiaGpu = new NvidiaNvmlGpuMonitor(wddmGpuSupp);

            _hardwareCoordinator = new HardwareMonitorCoordinator(cpuMonitor, [nvidiaGpu], memoryMonitor);

            var discovery = new OllamaDiscoveryService(WindowsTcpListenerInspector.FindOllamaListeningUrls);
            var logParser = new OllamaLogParser();
            _ollamaMonitor = new OllamaMonitorService(discovery, logParser);
            _proxyService = new OllamaInferenceProxy
            {
                OnContextUsageObserved = _ollamaMonitor.RecordObservedContextUsage
            };

            // Automated benchmark runs can opt into a separate settings file.
            // Normal interactive launches always retain the existing user settings.
            string? benchmarkSettingsPath = BenchmarkGuiSeconds > 0
                ? Environment.GetEnvironmentVariable("LLM_INSPECTOR_BENCHMARK_SETTINGS")
                : null;
            var settingsService = new SettingsService(benchmarkSettingsPath);
            var locService = new LocalizationService();

            _mainViewModel = new MainWindowViewModel(
                _hardwareCoordinator,
                _ollamaMonitor,
                _proxyService,
                settingsService,
                locService);

            if (BenchmarkIntervalOverrideMs.HasValue && AppSettings.AllowedIntervalsMs.Contains(BenchmarkIntervalOverrideMs.Value))
            {
                _mainViewModel.SelectedIntervalMs = BenchmarkIntervalOverrideMs.Value;
            }

            if (BenchmarkEnableProxy)
            {
                _mainViewModel.DetailedProxyEnabled = true;
            }

            var mainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += OnShutdownRequested;

            _ = InitializeAndRunAutomationAsync(mainWindow, desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAndRunAutomationAsync(MainWindow mainWindow, IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_mainViewModel is null || _hardwareCoordinator is null)
        {
            return;
        }

        await _mainViewModel.InitializeAsync();
        double startupMs = Program.StartupStopwatch.Elapsed.TotalMilliseconds;

        if (!string.IsNullOrWhiteSpace(ScreenshotOutputDirectory))
        {
            await Task.Delay(2000);
            await mainWindow.CaptureAllScreensAsync(ScreenshotOutputDirectory);
            desktop.Shutdown(0);
            return;
        }

        if (BenchmarkGuiSeconds > 0 && !string.IsNullOrWhiteSpace(BenchmarkGuiOutputPath))
        {
            var cpuSamples = new List<double>();
            var wsSamplesMb = new List<double>();
            var privSamplesMb = new List<double>();
            var vramSamplesMb = new List<double>();
            int selfPid = Environment.ProcessId;

            // Let JIT, initial rendering and hardware discovery settle.
            await Task.Delay(TimeSpan.FromSeconds(30));
            for (int i = 0; i < BenchmarkGuiSeconds; i++)
            {
                await Task.Delay(1000);
                HardwareSnapshot? snap = _hardwareCoordinator.LatestSnapshot;
                if (snap is null)
                {
                    continue;
                }

                if (snap.AppCpuPercent.IsAvailable)
                {
                    cpuSamples.Add(snap.AppCpuPercent.Value);
                }
                wsSamplesMb.Add(snap.AppWorkingSetBytes.Value / (1024.0 * 1024.0));
                privSamplesMb.Add(snap.AppPrivateBytes.Value / (1024.0 * 1024.0));

                if (snap.Gpus.Count > 0)
                {
                    GpuProcessUsage? selfGpu = snap.Gpus[0].Processes.FirstOrDefault(p => p.Pid == selfPid);
                    if (selfGpu is not null && selfGpu.VramBytes.IsAvailable)
                    {
                        vramSamplesMb.Add(selfGpu.VramBytes.Value / (1024.0 * 1024.0));
                    }
                }
            }

            var report = new
            {
                startupMs,
                durationSeconds = BenchmarkGuiSeconds,
                warmupSeconds = 30,
                cpuSampleCount = cpuSamples.Count,
                vramSampleCount = vramSamplesMb.Count,
                intervalMs = _mainViewModel.SelectedIntervalMs,
                proxyEnabled = _proxyService?.IsRunning ?? false,
                cpuAvgPercent = cpuSamples.Count > 0 ? cpuSamples.Average() : (double?)null,
                cpuMaxPercent = cpuSamples.Count > 0 ? cpuSamples.Max() : (double?)null,
                workingSetAvgMb = wsSamplesMb.Count > 0 ? wsSamplesMb.Average() : (double?)null,
                workingSetMaxMb = wsSamplesMb.Count > 0 ? wsSamplesMb.Max() : (double?)null,
                privateBytesAvgMb = privSamplesMb.Count > 0 ? privSamplesMb.Average() : (double?)null,
                privateBytesMaxMb = privSamplesMb.Count > 0 ? privSamplesMb.Max() : (double?)null,
                dedicatedVramAvgMb = vramSamplesMb.Count > 0 ? vramSamplesMb.Average() : (double?)null,
                dedicatedVramMaxMb = vramSamplesMb.Count > 0 ? vramSamplesMb.Max() : (double?)null
            };

            string? dir = Path.GetDirectoryName(BenchmarkGuiOutputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(BenchmarkGuiOutputPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            desktop.Shutdown(0);
        }
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _mainViewModel?.Dispose();
        _hardwareCoordinator?.Dispose();
        _ollamaMonitor?.Dispose();
        if (_proxyService is not null)
        {
            try
            {
                _proxyService.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }
    }
}
