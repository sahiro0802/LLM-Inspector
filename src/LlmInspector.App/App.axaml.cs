using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using LlmInspector.App.ViewModels;
using LlmInspector.App.Views;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Localization;
using LlmInspector.Core.Services;
using LlmInspector.Gpu.Nvidia;
using LlmInspector.Ollama;
using LlmInspector.Platform.Windows;

namespace LlmInspector.App;

public sealed class App : Application
{
    public static string? ScreenshotOutputDirectory { get; set; }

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

            var settingsService = new SettingsService();
            var locService = new LocalizationService();

            _mainViewModel = new MainWindowViewModel(
                _hardwareCoordinator,
                _ollamaMonitor,
                _proxyService,
                settingsService,
                locService);

            var mainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += OnShutdownRequested;

            _ = InitializeAndMaybeCaptureAsync(mainWindow, desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAndMaybeCaptureAsync(MainWindow mainWindow, IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_mainViewModel is null)
        {
            return;
        }

        await _mainViewModel.InitializeAsync();

        if (!string.IsNullOrWhiteSpace(ScreenshotOutputDirectory))
        {
            // Allow 1.5s for initial samples and charts to populate cleanly
            await Task.Delay(1500);
            await mainWindow.CaptureAllScreensAsync(ScreenshotOutputDirectory);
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
