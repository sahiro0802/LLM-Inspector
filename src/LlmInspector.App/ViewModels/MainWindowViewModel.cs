using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LlmInspector.App.Controls;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Localization;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using LlmInspector.Core.Services;
using LlmInspector.Ollama;

namespace LlmInspector.App.ViewModels;

public enum NavPage
{
    Overview,
    Inference,
    ModelPlacement,
    Hardware,
    History,
    Settings
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IHardwareMonitorCoordinator _hardwareCoordinator;
    private readonly IOllamaMonitorService _ollamaMonitor;
    private readonly IInferenceProxyService _proxyService;
    private readonly SettingsService _settingsService;
    private readonly LocalizationService _loc;
    private readonly InternalBenchmarkClient _benchmarkClient = new();

    private readonly ChartTimeline _chartTimeline = new();

    private CancellationTokenSource? _ollamaPollCts;
    private Task? _ollamaPollTask;
    private CancellationTokenSource? _benchmarkCts;
    private AppSettings _settings;
    private bool _disposed;

    [ObservableProperty] private NavPage _currentPage = NavPage.Overview;
    [ObservableProperty] private bool _isMonitoring = true;
    [ObservableProperty] private bool _isDarkTheme = true;
    [ObservableProperty] private bool _isJapanese = true;
    [ObservableProperty] private int _selectedIntervalMs = 1000;
    [ObservableProperty] private string _customOllamaEndpoint = string.Empty;
    [ObservableProperty] private bool _detailedProxyEnabled;
    [ObservableProperty] private string _proxyListenUrl = "http://127.0.0.1:11435";
    [ObservableProperty] private bool _sanitizeExports = true;

    // Header / Status Bar
    [ObservableProperty] private string _statusMonitorText = "Monitoring";
    [ObservableProperty] private string _statusOllamaText = "Ollama Disconnected";
    [ObservableProperty] private string _statusProxyText = "Read-Only Mode";
    [ObservableProperty] private string _statusAppFootprintText = "App: --";

    // Overview Big KPIs
    [ObservableProperty] private string _cpuHeadline = "-- %";
    [ObservableProperty] private string _cpuSubtext = "";
    [ObservableProperty] private string _cpuTag = "[U]";

    [ObservableProperty] private string _gpuHeadline = "-- %";
    [ObservableProperty] private string _gpuSubtext = "";
    [ObservableProperty] private string _gpuTag = "[U]";

    [ObservableProperty] private string _vramHeadline = "-- / --";
    [ObservableProperty] private string _vramSubtext = "";
    [ObservableProperty] private string _vramTag = "[U]";

    [ObservableProperty] private string _ramHeadline = "-- / --";
    [ObservableProperty] private string _ramSubtext = "";
    [ObservableProperty] private string _ramTag = "[U]";

    [ObservableProperty] private string _genSpeedHeadline = "Unavailable";
    [ObservableProperty] private string _genSpeedSubtext = "Read-Only Mode";
    [ObservableProperty] private string _genSpeedTag = "[U]";

    // Charts
    [ObservableProperty] private string _chartTokenScaleText = "tok/s: 0 - 20";
    [ObservableProperty] private IReadOnlyList<ChartSeries> _overviewComparisonSeries = Array.Empty<ChartSeries>();
    [ObservableProperty] private IReadOnlyList<ChartSeries> _cpuChartSeries = Array.Empty<ChartSeries>();
    [ObservableProperty] private IReadOnlyList<ChartSeries> _gpuChartSeries = Array.Empty<ChartSeries>();
    [ObservableProperty] private IReadOnlyList<ChartSeries> _inferenceChartSeries = Array.Empty<ChartSeries>();

    // Hardware Detail
    [ObservableProperty] private string _cpuName = "Detecting...";
    [ObservableProperty] private string _cpuCoresText = "--";
    [ObservableProperty] private string _cpuClockText = "Unavailable";
    [ObservableProperty] private string _cpuClockTag = "[U]";
    [ObservableProperty] private string _cpuTempText = "Unavailable";
    [ObservableProperty] private string _cpuTempTag = "[U]";
    [ObservableProperty] private string _ramTotalText = "--";
    [ObservableProperty] private string _ramUsedText = "--";
    [ObservableProperty] private string _ramAvailableText = "--";
    [ObservableProperty] private string _ollamaRamText = "--";

    // Ollama Info
    [ObservableProperty] private string _ollamaEndpointText = "Not discovered";
    [ObservableProperty] private string _ollamaVersionText = "Unavailable";
    [ObservableProperty] private string _ollamaDiscoverySource = "--";
    [ObservableProperty] private string _proxyStatusMessage = "";

    // Internal Benchmark Client
    [ObservableProperty] private string _selectedBenchmarkModel = "";
    [ObservableProperty] private string _benchmarkPrompt = "Explain in two short sentences why VRAM bandwidth matters for LLM token generation.";
    [ObservableProperty] private bool _isBenchmarkRunning;
    [ObservableProperty] private string _benchmarkResultText = "";
    [ObservableProperty] private string _exportStatusText = "";

    // Localized Labels
    [ObservableProperty] private string _navOverviewLabel = "概要 (Overview)";
    [ObservableProperty] private string _navInferenceLabel = "推論 (Inference)";
    [ObservableProperty] private string _navPlacementLabel = "モデル配置 (Placement)";
    [ObservableProperty] private string _navHardwareLabel = "ハードウェア (Hardware)";
    [ObservableProperty] private string _navHistoryLabel = "履歴 (History)";
    [ObservableProperty] private string _navSettingsLabel = "設定 (Settings)";
    [ObservableProperty] private string _btnStartPauseLabel = "開始 / 一時停止";
    [ObservableProperty] private string _btnRefreshLabel = "更新";
    [ObservableProperty] private string _btnRunTestLabel = "テスト実行";
    [ObservableProperty] private string _btnCancelLabel = "キャンセル";
    [ObservableProperty] private string _btnExportCsvLabel = "CSV 出力";
    [ObservableProperty] private string _btnExportJsonLabel = "JSON 出力";
    [ObservableProperty] private string _btnClearLabel = "クリア";
    [ObservableProperty] private string _overviewTitleLabel = "概要 (Overview)";
    [ObservableProperty] private string _overviewChartTitleLabel = "";
    [ObservableProperty] private string _overviewOllamaSectionLabel = "";
    [ObservableProperty] private string _overviewNoModelsLabel = "";
    [ObservableProperty] private string _inferenceTitleLabel = "";
    [ObservableProperty] private string _inferenceNoticeText = "";
    [ObservableProperty] private string _inferenceEnableProxyLabel = "";
    [ObservableProperty] private string _inferenceChartTitleLabel = "";
    [ObservableProperty] private string _inferenceActiveTitleLabel = "";
    [ObservableProperty] private string _inferenceNoActiveLabel = "";
    [ObservableProperty] private string _inferenceTestClientLabel = "";
    [ObservableProperty] private string _placementTitleLabel = "";
    [ObservableProperty] private string _placementNoteText = "";
    [ObservableProperty] private string _placementEmptyLabel = "";
    [ObservableProperty] private string _hardwareTitleLabel = "";
    [ObservableProperty] private string _hardwareRamSectionLabel = "";
    [ObservableProperty] private string _hardwareProcessesSectionLabel = "";
    [ObservableProperty] private string _historyTitleLabel = "";
    [ObservableProperty] private string _historyEmptyLabel = "";
    [ObservableProperty] private string _settingsTitleLabel = "";
    [ObservableProperty] private string _settingsIntervalLabel = "";
    [ObservableProperty] private string _settingsDarkModeLabel = "";
    [ObservableProperty] private string _settingsJapaneseUiLabel = "";
    [ObservableProperty] private string _settingsOllamaEndpointLabel = "";
    [ObservableProperty] private string _settingsProxyEnableLabel = "";
    [ObservableProperty] private string _settingsSanitizeExportLabel = "";

    public bool HasNoLoadedModels => LoadedModels.Count == 0;
    public bool HasNoActiveRequests => ActiveRequests.Count == 0;
    public bool HasNoHistory => HistoryRows.Count == 0;

    public ObservableCollection<string> CoreUtilizationLabels { get; } = new();
    public ObservableCollection<GpuCardDisplay> GpuCards { get; } = new();
    public ObservableCollection<ProcessRowDisplay> CpuProcesses { get; } = new();
    public ObservableCollection<ModelPlacementRowDisplay> LoadedModels { get; } = new();
    public ObservableCollection<string> InstalledModelNames { get; } = new();
    public ObservableCollection<ActiveRequestRowDisplay> ActiveRequests { get; } = new();
    public ObservableCollection<HistoryRowDisplay> HistoryRows { get; } = new();

    public int[] AllowedIntervals => AppSettings.AllowedIntervalsMs;

    public bool IsOverviewVisible => CurrentPage == NavPage.Overview;
    public bool IsInferenceVisible => CurrentPage == NavPage.Inference;
    public bool IsModelPlacementVisible => CurrentPage == NavPage.ModelPlacement;
    public bool IsHardwareVisible => CurrentPage == NavPage.Hardware;
    public bool IsHistoryVisible => CurrentPage == NavPage.History;
    public bool IsSettingsVisible => CurrentPage == NavPage.Settings;

    public MainWindowViewModel(
        IHardwareMonitorCoordinator hardwareCoordinator,
        IOllamaMonitorService ollamaMonitor,
        IInferenceProxyService proxyService,
        SettingsService settingsService,
        LocalizationService localizationService)
    {
        _hardwareCoordinator = hardwareCoordinator;
        _ollamaMonitor = ollamaMonitor;
        _proxyService = proxyService;
        _settingsService = settingsService;
        _loc = localizationService;

        _settings = _settingsService.Load();
        _selectedIntervalMs = _settings.SamplingIntervalMs;
        _isDarkTheme = _settings.Theme == AppThemeMode.Dark;
        _isJapanese = _settings.Language == AppLanguage.Japanese;
        _customOllamaEndpoint = _settings.CustomOllamaEndpoint;
        _detailedProxyEnabled = _settings.DetailedProxyEnabled;
        _proxyListenUrl = _settings.ProxyListenUrl;
        _sanitizeExports = _settings.SanitizeExports;

        _loc.CurrentLanguage = _settings.Language;
        _hardwareCoordinator.SamplingInterval = TimeSpan.FromMilliseconds(_selectedIntervalMs);
        _ollamaMonitor.CustomEndpointUrl = _customOllamaEndpoint;

        _hardwareCoordinator.SnapshotUpdated += OnHardwareSnapshotUpdated;
        _ollamaMonitor.SnapshotUpdated += OnOllamaSnapshotUpdated;
        _proxyService.ActiveInferenceUpdated += OnActiveInferenceUpdated;
        _proxyService.InferenceCompleted += OnInferenceCompleted;

        LoadedModels.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoLoadedModels));
        ActiveRequests.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoActiveRequests));
        HistoryRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoHistory));

        ApplyTheme();
        RefreshLocalizedStrings();
    }

    public async Task InitializeAsync()
    {
        _hardwareCoordinator.Start();
        StartOllamaPolling();

        // Initial synchronous-style sample so UI is populated quickly
        try
        {
            HardwareSnapshot hw = await _hardwareCoordinator.SampleOnceAsync();
            UpdateHardwareUi(hw);
            OllamaSnapshot ol = await _ollamaMonitor.PollOnceAsync();
            UpdateOllamaUi(ol);
        }
        catch
        {
        }

        if (DetailedProxyEnabled)
        {
            await ToggleProxyAsync(true);
        }
    }

    partial void OnCurrentPageChanged(NavPage value)
    {
        OnPropertyChanged(nameof(IsOverviewVisible));
        OnPropertyChanged(nameof(IsInferenceVisible));
        OnPropertyChanged(nameof(IsModelPlacementVisible));
        OnPropertyChanged(nameof(IsHardwareVisible));
        OnPropertyChanged(nameof(IsHistoryVisible));
        OnPropertyChanged(nameof(IsSettingsVisible));
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        _settings.Theme = value ? AppThemeMode.Dark : AppThemeMode.Light;
        ApplyTheme();
        _settingsService.Save(_settings);
    }

    partial void OnIsJapaneseChanged(bool value)
    {
        _settings.Language = value ? AppLanguage.Japanese : AppLanguage.English;
        _loc.CurrentLanguage = _settings.Language;
        RefreshLocalizedStrings();
        _settingsService.Save(_settings);
    }

    partial void OnSelectedIntervalMsChanged(int value)
    {
        if (AppSettings.AllowedIntervalsMs.Contains(value))
        {
            _hardwareCoordinator.SamplingInterval = TimeSpan.FromMilliseconds(value);
            _settings.SamplingIntervalMs = value;
            _settingsService.Save(_settings);
        }
    }

    partial void OnCustomOllamaEndpointChanged(string value)
    {
        _ollamaMonitor.CustomEndpointUrl = value;
        _settings.CustomOllamaEndpoint = value;
        _settingsService.Save(_settings);
    }

    partial void OnSanitizeExportsChanged(bool value)
    {
        _settings.SanitizeExports = value;
        _settingsService.Save(_settings);
    }

    partial void OnProxyListenUrlChanged(string value)
    {
        _settings.ProxyListenUrl = value;
        _settingsService.Save(_settings);
    }

    partial void OnDetailedProxyEnabledChanged(bool value)
    {
        _settings.DetailedProxyEnabled = value;
        _settingsService.Save(_settings);
        _ = ToggleProxyAsync(value);
    }

    [RelayCommand]
    private void Navigate(NavPage page) => CurrentPage = page;

    [RelayCommand]
    private void ToggleMonitoring()
    {
        if (IsMonitoring)
        {
            _hardwareCoordinator.Stop();
            StopOllamaPolling();
            IsMonitoring = false;
        }
        else
        {
            _hardwareCoordinator.Start();
            StartOllamaPolling();
            IsMonitoring = true;
        }
        RefreshStatusBadges();
    }

    [RelayCommand]
    private async Task RefreshNowAsync()
    {
        HardwareSnapshot hw = await _hardwareCoordinator.SampleOnceAsync();
        UpdateHardwareUi(hw);
        OllamaSnapshot ol = await _ollamaMonitor.PollOnceAsync();
        UpdateOllamaUi(ol);
    }

    [RelayCommand]
    private async Task RunBenchmarkAsync()
    {
        if (IsBenchmarkRunning || string.IsNullOrWhiteSpace(SelectedBenchmarkModel))
        {
            return;
        }

        string targetEndpoint = _proxyService.IsRunning
            ? _proxyService.ListenUrl
            : (_ollamaMonitor.LatestSnapshot?.EndpointUrl ?? "http://127.0.0.1:11434");

        IsBenchmarkRunning = true;
        BenchmarkResultText = IsJapanese ? "推論を実行中..." : "Running inference...";
        _benchmarkCts = new CancellationTokenSource();

        try
        {
            BenchmarkRunResult res = await _benchmarkClient.RunGenerateAsync(
                targetEndpoint,
                SelectedBenchmarkModel,
                BenchmarkPrompt,
                numPredict: 96,
                temperature: 0.0,
                seed: 42,
                _benchmarkCts.Token);

            BenchmarkResultText = res.Success
                ? $"OK | Out: {res.OutputTokens} tok | Eval: {res.EvalTokPerSec:F1} tok/s | Prompt: {res.PromptTokPerSec:F1} tok/s | Load: {res.LoadDurationMs:F0} ms | Total: {res.TotalDurationMs:F0} ms"
                : $"Failed/Cancelled: {res.Error} ({res.WallClockMs:F0} ms)";
        }
        finally
        {
            IsBenchmarkRunning = false;
            _benchmarkCts?.Dispose();
            _benchmarkCts = null;
        }
    }

    [RelayCommand]
    private void CancelBenchmark()
    {
        _benchmarkCts?.Cancel();
    }

    [RelayCommand]
    private void ClearHistory()
    {
        _proxyService.ClearHistory();
        HistoryRows.Clear();
    }

    [RelayCommand]
    private void ExportHistoryCsv()
    {
        string csv = ExportService.ExportHistoryToCsv(_proxyService.History, SanitizeExports);
        string path = WriteExportFile("inference-history", "csv", csv);
        ExportStatusText = $"Exported: {path}";
    }

    [RelayCommand]
    private void ExportHistoryJson()
    {
        string json = ExportService.ExportDiagnosticsToJson(
            _hardwareCoordinator.LatestSnapshot,
            _ollamaMonitor.LatestSnapshot,
            _proxyService.History,
            SanitizeExports);
        string path = WriteExportFile("diagnostics-export", "json", json);
        ExportStatusText = $"Exported: {path}";
    }

    private static string WriteExportFile(string prefix, string ext, string content)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LLM-Inspector",
            "exports");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}");
        File.WriteAllText(file, content);
        return file;
    }

    private async Task ToggleProxyAsync(bool enable)
    {
        try
        {
            if (enable)
            {
                string upstream = _ollamaMonitor.LatestSnapshot?.EndpointUrl
                    ?? OllamaDiscoveryService.NormalizeBaseUrl(CustomOllamaEndpoint)
                    ?? "http://127.0.0.1:11434";

                await _proxyService.StartAsync(ProxyListenUrl, upstream);
                ProxyStatusMessage = $"Proxy listening on {_proxyService.ListenUrl} -> {_proxyService.UpstreamUrl}";
            }
            else
            {
                await _proxyService.StopAsync();
                ProxyStatusMessage = "Proxy stopped (Read-Only Mode)";
            }
        }
        catch (Exception ex)
        {
            ProxyStatusMessage = $"Proxy error: {ex.Message}";
        }

        Dispatcher.UIThread.Post(RefreshStatusBadges);
    }

    private void StartOllamaPolling()
    {
        if (_ollamaPollTask is { IsCompleted: false })
        {
            return;
        }

        _ollamaPollCts = new CancellationTokenSource();
        CancellationToken ct = _ollamaPollCts.Token;
        _ollamaPollTask = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _ollamaMonitor.PollOnceAsync(ct);
                }
                catch
                {
                }

                try
                {
                    await Task.Delay(Math.Max(1000, SelectedIntervalMs), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, ct);
    }

    private void StopOllamaPolling()
    {
        _ollamaPollCts?.Cancel();
        _ollamaPollCts?.Dispose();
        _ollamaPollCts = null;
    }

    private void OnHardwareSnapshotUpdated(object? sender, HardwareSnapshot snapshot)
    {
        Dispatcher.UIThread.Post(() => UpdateHardwareUi(snapshot));
    }

    private void OnOllamaSnapshotUpdated(object? sender, OllamaSnapshot snapshot)
    {
        Dispatcher.UIThread.Post(() => UpdateOllamaUi(snapshot));
    }

    private void OnActiveInferenceUpdated(object? sender, InferenceTelemetrySnapshot snap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (snap.CurrentTokensPerSec.IsAvailable)
            {
                GenSpeedHeadline = $"{snap.CurrentTokensPerSec.Value:F1} tok/s";
                GenSpeedSubtext = $"{snap.ModelName} | Avg {MetricFormatHelpers.FormatMetricDouble(snap.AverageTokensPerSec)}";
                GenSpeedTag = snap.CurrentTokensPerSec.Reliability.ToShortTag();
            }
            else if (snap.AverageTokensPerSec.IsAvailable)
            {
                GenSpeedHeadline = $"{snap.AverageTokensPerSec.Value:F1} tok/s";
                GenSpeedSubtext = $"{snap.ModelName} | {snap.State}";
                GenSpeedTag = snap.AverageTokensPerSec.Reliability.ToShortTag();
            }

            RefreshActiveRequests();
        });
    }

    private void OnInferenceCompleted(object? sender, InferenceHistoryEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _lastOllamaCompletion = entry;
            HistoryRows.Insert(0, new HistoryRowDisplay(
                entry.RequestId,
                entry.ModelName,
                entry.FinalState.ToString(),
                entry.StartedAtUtc.ToLocalTime().ToString("HH:mm:ss"),
                MetricFormatHelpers.FormatMetricInt(entry.InputTokens),
                MetricFormatHelpers.FormatMetricInt(entry.OutputTokens),
                MetricFormatHelpers.FormatMetricDouble(entry.AverageTokensPerSec),
                MetricFormatHelpers.FormatMetricDouble(entry.PromptEvalTokensPerSec),
                MetricFormatHelpers.FormatMetricDouble(entry.TtftMs, "F0"),
                MetricFormatHelpers.FormatMetricDouble(entry.TimeToFirstVisibleAnswerMs, "F0"),
                MetricFormatHelpers.FormatMetricDouble(entry.TotalDurationMs, "F0"),
                entry.ErrorMessage ?? ""));

            while (HistoryRows.Count > 200)
            {
                HistoryRows.RemoveAt(HistoryRows.Count - 1);
            }
        });
    }

    private void RefreshActiveRequests()
    {
        var next = _proxyService.ActiveRequests.Select(r => new ActiveRequestRowDisplay(
                r.RequestId,
                r.ModelName,
                r.State.ToString(),
                MetricFormatHelpers.FormatMetricDouble(r.CurrentTokensPerSec),
                MetricFormatHelpers.FormatMetricDouble(r.AverageTokensPerSec),
                MetricFormatHelpers.FormatMetricDouble(r.MaxTokensPerSec),
                MetricFormatHelpers.FormatMetricDouble(r.PromptEvalTokensPerSec),
                $"In: {MetricFormatHelpers.FormatMetricInt(r.InputTokens)} / Out: {MetricFormatHelpers.FormatMetricInt(r.OutputTokens)}",
                MetricFormatHelpers.FormatMetricDouble(r.TtftMs, "F0"),
                MetricFormatHelpers.FormatMetricDouble(r.TimeToFirstVisibleAnswerMs, "F0"),
                MetricFormatHelpers.FormatMetricDouble(r.ModelLoadDurationMs, "F0"),
                MetricFormatHelpers.FormatMetricDouble(r.TotalDurationMs, "F0"),
                r.OutputTokens.Reliability.ToShortTag())).ToArray();
        CollectionSync.ByKey(ActiveRequests, next, r => r.RequestId,
            (current, incoming) => current.UpdateFrom(incoming));
    }

    private void UpdateHardwareUi(HardwareSnapshot hw)
    {
        // CPU
        CpuName = hw.Cpu.Name.Value ?? "CPU";
        CpuCoresText = $"{hw.Cpu.PhysicalCores} Cores / {hw.Cpu.LogicalProcessors} Logical";
        double cpuVal = hw.Cpu.TotalUtilizationPercent.IsAvailable ? hw.Cpu.TotalUtilizationPercent.Value : double.NaN;
        CpuHeadline = hw.Cpu.TotalUtilizationPercent.IsAvailable ? $"{cpuVal:F1} %" : "Unavailable";
        CpuSubtext = $"{CpuCoresText} | {MetricFormatHelpers.FormatMetricDouble(hw.Cpu.ClockMHz, "F0")}";
        CpuTag = hw.Cpu.TotalUtilizationPercent.Reliability.ToShortTag();

        CpuClockText = MetricFormatHelpers.FormatMetricDouble(hw.Cpu.ClockMHz, "F0");
        CpuClockTag = hw.Cpu.ClockMHz.Reliability.ToShortTag();
        CpuTempText = MetricFormatHelpers.FormatMetricDouble(hw.Cpu.TemperatureCelsius, "F1");
        CpuTempTag = hw.Cpu.TemperatureCelsius.Reliability.ToShortTag();

        var coreLabels = hw.Cpu.CoreUtilizationsPercent.Select((c, i) =>
            $"C{i:00}: {(c.IsAvailable ? $"{c.Value:F0}%" : "N/A")}").ToArray();
        CollectionSync.ByIndex(CoreUtilizationLabels, coreLabels);

        var cpuProcesses = hw.Cpu.TopProcesses.Select(p => new ProcessRowDisplay(
                p.Pid,
                p.Name,
                MetricFormatHelpers.FormatMetricDouble(p.CpuPercent),
                MetricFormatHelpers.FormatMetricBytes(p.WorkingSetBytes),
                p.CpuPercent.Reliability.ToShortTag(),
                p.IsOllamaRelated)).ToArray();
        CollectionSync.ByKey(CpuProcesses, cpuProcesses, p => (p.Pid, p.Name),
            (current, incoming) => current.UpdateFrom(incoming));

        // GPU
        var gpuCards = new List<GpuCardDisplay>(hw.Gpus.Count);
        double primaryGpuUtil = double.NaN;
        double primaryVramPct = double.NaN;
        if (hw.Gpus.Count > 0)
        {
            GpuSnapshot primary = hw.Gpus[0];
            primaryGpuUtil = primary.GpuUtilizationPercent.IsAvailable ? primary.GpuUtilizationPercent.Value : double.NaN;
            GpuHeadline = primary.GpuUtilizationPercent.IsAvailable ? $"{primaryGpuUtil:F0} %" : "Unavailable";
            GpuSubtext = $"{primary.Name.Value} | {MetricFormatHelpers.FormatMetricDouble(primary.TemperatureCelsius, "F0")} | {MetricFormatHelpers.FormatMetricDouble(primary.PowerDrawWatts, "F1")}";
            GpuTag = primary.GpuUtilizationPercent.Reliability.ToShortTag();

            if (primary.VramUsedBytes.IsAvailable && primary.VramTotalBytes.IsAvailable && primary.VramTotalBytes.Value > 0)
            {
                primaryVramPct = (double)primary.VramUsedBytes.Value / primary.VramTotalBytes.Value * 100.0;
                VramHeadline = $"{MetricFormatHelpers.FormatBytes(primary.VramUsedBytes.Value)} / {MetricFormatHelpers.FormatBytes(primary.VramTotalBytes.Value)}";
                VramSubtext = $"{primaryVramPct:F1}% | MemCtrl {MetricFormatHelpers.FormatMetricDouble(primary.MemoryControllerUtilizationPercent, "F0")}";
                VramTag = primary.VramUsedBytes.Reliability.ToShortTag();
            }

            foreach (GpuSnapshot g in hw.Gpus)
            {
                var procRows = g.Processes.Select(gp => new ProcessRowDisplay(
                    gp.Pid,
                    gp.ProcessName,
                    MetricFormatHelpers.FormatMetricDouble(gp.GpuEngineUtilizationPercent),
                    MetricFormatHelpers.FormatMetricBytes(gp.VramBytes),
                    gp.VramBytes.Reliability.ToShortTag(),
                    gp.IsOllamaRelated)).ToList();

                gpuCards.Add(new GpuCardDisplay(
                    g.Index,
                    g.Name.Value ?? $"GPU {g.Index}",
                    g.Vendor,
                    MetricFormatHelpers.FormatMetricDouble(g.GpuUtilizationPercent, "F0"),
                    g.GpuUtilizationPercent.Reliability.ToShortTag(),
                    $"{MetricFormatHelpers.FormatMetricBytes(g.VramUsedBytes)} / {MetricFormatHelpers.FormatMetricBytes(g.VramTotalBytes)}",
                    g.VramUsedBytes.Reliability.ToShortTag(),
                    MetricFormatHelpers.FormatMetricDouble(g.MemoryControllerUtilizationPercent, "F0"),
                    g.MemoryControllerUtilizationPercent.Reliability.ToShortTag(),
                    MetricFormatHelpers.FormatMetricDouble(g.TemperatureCelsius, "F1"),
                    g.TemperatureCelsius.Reliability.ToShortTag(),
                    $"{MetricFormatHelpers.FormatMetricDouble(g.PowerDrawWatts, "F1")} / {MetricFormatHelpers.FormatMetricDouble(g.PowerLimitWatts, "F0")}",
                    g.PowerDrawWatts.Reliability.ToShortTag(),
                    $"GPU {MetricFormatHelpers.FormatMetricDouble(g.GraphicsClockMHz, "F0")} | Mem {MetricFormatHelpers.FormatMetricDouble(g.MemoryClockMHz, "F0")}",
                    g.GraphicsClockMHz.Reliability.ToShortTag(),
                    $"TX {MetricFormatHelpers.FormatMetricDouble(g.PcieTxKBps, "F0")} | RX {MetricFormatHelpers.FormatMetricDouble(g.PcieRxKBps, "F0")}",
                    $"Gen{(g.PcieLinkGen.IsAvailable ? g.PcieLinkGen.Value.ToString() : "?")} x{(g.PcieLinkWidth.IsAvailable ? g.PcieLinkWidth.Value.ToString() : "?")}",
                    MetricFormatHelpers.FormatMetricDouble(g.FanSpeedPercent, "F0"),
                    procRows));
            }
        }
        else
        {
            GpuHeadline = "Unavailable";
            GpuSubtext = "No supported GPU detected";
            GpuTag = "[U]";
            VramHeadline = "Unavailable";
            VramTag = "[U]";
        }

        CollectionSync.ByKey(GpuCards, gpuCards, g => (g.Index, g.Name, g.Vendor),
            (current, incoming) => current.UpdateFrom(incoming));

        // RAM
        if (hw.Memory.TotalBytes.IsAvailable && hw.Memory.UsedBytes.IsAvailable && hw.Memory.TotalBytes.Value > 0)
        {
            double ramPct = (double)hw.Memory.UsedBytes.Value / hw.Memory.TotalBytes.Value * 100.0;
            RamHeadline = $"{MetricFormatHelpers.FormatBytes(hw.Memory.UsedBytes.Value)} / {MetricFormatHelpers.FormatBytes(hw.Memory.TotalBytes.Value)}";
            RamSubtext = $"{ramPct:F1}% | Ollama: {MetricFormatHelpers.FormatMetricBytes(hw.Memory.OllamaProcessesWorkingSetBytes)}";
            RamTag = hw.Memory.UsedBytes.Reliability.ToShortTag();
        }

        RamTotalText = MetricFormatHelpers.FormatMetricBytes(hw.Memory.TotalBytes);
        RamUsedText = MetricFormatHelpers.FormatMetricBytes(hw.Memory.UsedBytes);
        RamAvailableText = MetricFormatHelpers.FormatMetricBytes(hw.Memory.AvailableBytes);
        OllamaRamText = $"WS: {MetricFormatHelpers.FormatMetricBytes(hw.Memory.OllamaProcessesWorkingSetBytes)} | Private: {MetricFormatHelpers.FormatMetricBytes(hw.Memory.OllamaProcessesPrivateBytes)}";

        string appCpu = hw.AppCpuPercent.IsAvailable ? $"{hw.AppCpuPercent.Value:F2}%" : "--";
        string appRam = MetricFormatHelpers.FormatMetricBytes(hw.AppWorkingSetBytes);
        StatusAppFootprintText = $"Inspector: CPU {appCpu} | RAM {appRam}";

        var (speed, requestId) = ChartTimeline.SampleInference(
            _proxyService.IsRunning, _proxyService.ActiveRequests, hw.TimestampUtc);
        if (_chartTimeline.TryAdd(new ChartFrame(hw.TimestampUtc, cpuVal,
            primaryGpuUtil, primaryVramPct, speed, requestId)))
        {
            UpdateCharts(hw.TimestampUtc);
            UpdateObservationUi(hw);
        }
    }

    private void UpdateOllamaUi(OllamaSnapshot ol)
    {
        OllamaEndpointText = ol.EndpointUrl ?? "Not reachable";
        OllamaVersionText = ol.Version.IsAvailable ? (ol.Version.Value ?? "Unavailable") : "Unavailable";
        OllamaDiscoverySource = ol.DiscoverySource;

        var loadedModels = ol.LoadedModels.Select(m => new ModelPlacementRowDisplay(
                m.ModelName,
                m.LoadState.ToString(),
                m.PlacementSummary,
                $"{(m.ParameterCount.IsAvailable ? m.ParameterCount.Value : "?")} / {(m.Architecture.IsAvailable ? m.Architecture.Value : "?")}",
                m.Quantization.IsAvailable ? (m.Quantization.Value ?? "?") : "Unavailable",
                $"{MetricFormatHelpers.FormatMetricBytes(m.ModelSizeBytes)} {m.ModelSizeBytes.Reliability.ToShortTag()}",
                $"{MetricFormatHelpers.FormatMetricBytes(m.GpuMemoryBytes)} {m.GpuMemoryBytes.Reliability.ToShortTag()}",
                $"{MetricFormatHelpers.FormatMetricBytes(m.CpuEstimatedMemoryBytes)} {m.CpuEstimatedMemoryBytes.Reliability.ToShortTag()}",
                $"{MetricFormatHelpers.FormatMetricDouble(m.VramPlacementPercent)} {m.VramPlacementPercent.Reliability.ToShortTag()}",
                m.GpuOffloadedLayers.IsAvailable && m.TotalLayers.IsAvailable
                    ? $"{m.GpuOffloadedLayers.Value}/{m.TotalLayers.Value} ({MetricFormatHelpers.FormatMetricDouble(m.LayerOffloadPercent)}) {m.LayerOffloadPercent.Reliability.ToShortTag()}"
                    : $"Unavailable {m.LayerOffloadPercent.Reliability.ToShortTag()}",
                $"Cfg: {MetricFormatHelpers.FormatMetricInt(m.ConfiguredContextLength)} | Act: {MetricFormatHelpers.FormatMetricInt(m.ActualContextUsageTokens)}",
                $"{MetricFormatHelpers.FormatMetricBytes(m.KvCacheBytes)} {m.KvCacheBytes.Reliability.ToShortTag()}",
                $"{m.LayerOffloadPercent.Note ?? m.VramPlacementPercent.Note ?? ""}")).ToArray();
        CollectionSync.ByKey(LoadedModels, loadedModels, m => m.ModelName,
            (current, incoming) => current.UpdateFrom(incoming));

        var names = ol.InstalledModels.Select(m => m.Name).ToList();
        if (!names.SequenceEqual(InstalledModelNames))
        {
            InstalledModelNames.Clear();
            foreach (string n in names)
            {
                InstalledModelNames.Add(n);
            }
            if (string.IsNullOrEmpty(SelectedBenchmarkModel) && InstalledModelNames.Count > 0)
            {
                SelectedBenchmarkModel = InstalledModelNames.FirstOrDefault(n => n.Contains("3b", StringComparison.OrdinalIgnoreCase))
                    ?? InstalledModelNames[0];
            }
        }

        RefreshStatusBadges();
    }

    private void UpdateCharts(DateTimeOffset endUtc)
    {
        ChartFrame[] frames = _chartTimeline.GetWindow(endUtc);
        ChartPoint[] cpuArr = frames.Select(f => new ChartPoint(f.TimestampUtc, f.CpuPercent)).ToArray();
        ChartPoint[] gpuArr = frames.Select(f => new ChartPoint(f.TimestampUtc, f.GpuPercent)).ToArray();
        ChartPoint[] tokArr = frames.Select(f => new ChartPoint(f.TimestampUtc, f.TokensPerSecond, f.RequestId)).ToArray();
        double maxTokObserved = tokArr.Select(p => p.Value).Where(double.IsFinite).DefaultIfEmpty(0).Max();
        double maxTok = Math.Max(20.0, Math.Ceiling(maxTokObserved * 1.15));
        ChartTokenScaleText = $"tok/s: 0 - {maxTok:F0}";

        OverviewComparisonSeries =
        [
            new ChartSeries("CPU %", cpuArr, Color.FromRgb(59, 130, 246), 100.0, endUtc),
            new ChartSeries("GPU %", gpuArr, Color.FromRgb(16, 185, 129), 100.0, endUtc),
            new ChartSeries("tok/s", tokArr, Color.FromRgb(245, 158, 11), maxTok, endUtc)
        ];

        CpuChartSeries = [new ChartSeries("CPU %", cpuArr, Color.FromRgb(59, 130, 246), 100.0, endUtc)];
        GpuChartSeries =
        [
            new ChartSeries("GPU %", gpuArr, Color.FromRgb(16, 185, 129), 100.0, endUtc),
            new ChartSeries("VRAM %", frames.Select(f => new ChartPoint(f.TimestampUtc, f.VramPercent)).ToArray(),
                Color.FromRgb(168, 85, 247), 100.0, endUtc)
        ];
        InferenceChartSeries = [new ChartSeries("tok/s", tokArr, Color.FromRgb(245, 158, 11), maxTok, endUtc)];
    }

    private void RefreshStatusBadges()
    {
        StatusMonitorText = IsMonitoring ? _loc["Status.Monitoring"] : _loc["Status.Paused"];
        bool connected = _ollamaMonitor.LatestSnapshot?.ConnectionState is OllamaConnectionState.ConnectedIdle or OllamaConnectionState.ConnectedLoaded;
        StatusOllamaText = connected
            ? $"{_loc["Status.OllamaConnected"]} ({OllamaVersionText})"
            : _loc["Status.OllamaDisconnected"];
        StatusProxyText = _proxyService.IsRunning ? _loc["Status.ProxyActive"] : _loc["Status.ProxyInactive"];
    }

    private void RefreshLocalizedStrings()
    {
        NavOverviewLabel = _loc["Nav.Overview"];
        NavInferenceLabel = _loc["Nav.Inference"];
        NavPlacementLabel = _loc["Nav.ModelPlacement"];
        NavHardwareLabel = _loc["Nav.Hardware"];
        NavHistoryLabel = _loc["Nav.History"];
        NavSettingsLabel = _loc["Nav.Settings"];
        BtnStartPauseLabel = _loc["Btn.StartPause"];
        BtnRefreshLabel = _loc["Btn.Refresh"];
        BtnRunTestLabel = _loc["Btn.RunTest"];
        BtnCancelLabel = _loc["Btn.Cancel"];
        BtnExportCsvLabel = _loc["Btn.ExportCsv"];
        BtnExportJsonLabel = _loc["Btn.ExportJson"];
        BtnClearLabel = _loc["Btn.Clear"];
        OverviewTitleLabel = _loc["Overview.Title"];
        OverviewChartTitleLabel = _loc["Overview.ChartTitle"];
        OverviewOllamaSectionLabel = _loc["Overview.OllamaSection"];
        OverviewNoModelsLabel = _loc["Overview.NoModels"];
        InferenceTitleLabel = _loc["Inference.Title"];
        InferenceNoticeText = _loc["Inference.ModeNotice"];
        InferenceEnableProxyLabel = _loc["Inference.EnableProxy"];
        InferenceChartTitleLabel = _loc["Inference.ChartTitle"];
        InferenceActiveTitleLabel = _loc["Inference.ActiveTitle"];
        InferenceNoActiveLabel = _loc["Inference.NoActive"];
        InferenceTestClientLabel = _loc["Inference.TestClient"];
        PlacementTitleLabel = _loc["Placement.Title"];
        PlacementNoteText = _loc["Placement.Note"];
        PlacementEmptyLabel = _loc["Placement.Empty"];
        HardwareTitleLabel = _loc["Hardware.Title"];
        HardwareRamSectionLabel = _loc["Hardware.RamSection"];
        HardwareProcessesSectionLabel = _loc["Hardware.ProcessesSection"];
        HistoryTitleLabel = _loc["History.Title"];
        HistoryEmptyLabel = _loc["History.Empty"];
        SettingsTitleLabel = _loc["Settings.Title"];
        SettingsIntervalLabel = _loc["Settings.Interval"];
        SettingsDarkModeLabel = _loc["Settings.DarkMode"];
        SettingsJapaneseUiLabel = _loc["Settings.JapaneseUi"];
        SettingsOllamaEndpointLabel = _loc["Settings.OllamaEndpoint"];
        SettingsProxyEnableLabel = _loc["Settings.ProxyEnable"];
        SettingsSanitizeExportLabel = _loc["Settings.SanitizeExport"];
        RefreshStatusBadges();
    }

    private void ApplyTheme()
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = IsDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        DisposeExternalEngines();
        _hardwareCoordinator.SnapshotUpdated -= OnHardwareSnapshotUpdated;
        _ollamaMonitor.SnapshotUpdated -= OnOllamaSnapshotUpdated;
        _proxyService.ActiveInferenceUpdated -= OnActiveInferenceUpdated;
        _proxyService.InferenceCompleted -= OnInferenceCompleted;
        StopOllamaPolling();
        _benchmarkCts?.Cancel();
        _benchmarkClient.Dispose();
    }
}
