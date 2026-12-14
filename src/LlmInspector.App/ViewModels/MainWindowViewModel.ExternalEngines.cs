using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LlmInspector.Core.Engines;
using LlmInspector.Core.Metrics;

namespace LlmInspector.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ExternalEngineMonitor _externalMonitor = new();
    private readonly CancellationTokenSource _externalLifetime = new();
    private DispatcherTimer? _externalTimer;
    private bool _externalBusy;
    private int _externalRevision;

    [ObservableProperty] private bool _externalMonitoringEnabled;
    [ObservableProperty] private string _llamaCppEndpoint = "";
    [ObservableProperty] private string _lmStudioEndpoint = "http://127.0.0.1:1234";
    [ObservableProperty] private string _strataEndpoint = "http://127.0.0.1:8080";
    [ObservableProperty] private string _llamaCppSummary = "Disabled";
    [ObservableProperty] private string _lmStudioSummary = "Disabled";
    [ObservableProperty] private string _strataSummary = "Disabled";

    partial void OnExternalMonitoringEnabledChanged(bool value)
    {
        InvalidateExternalResults();
        if (!value) _externalTimer?.Stop();
        else if (!_disposed)
        {
            if (_externalTimer is null)
            {
                _externalTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _externalTimer.Tick += ExternalTimerTick;
            }
            _externalTimer.Start();
            _ = PollExternalEnginesAsync();
        }
    }
    partial void OnLlamaCppEndpointChanged(string value) => InvalidateExternalResults();
    partial void OnLmStudioEndpointChanged(string value) => InvalidateExternalResults();
    partial void OnStrataEndpointChanged(string value) => InvalidateExternalResults();
    partial void OnIsMonitoringChanged(bool value)
    {
        InvalidateExternalResults();
        _loadDiagnostics.Clear();
        LoadDiagnosisText = "Awaiting samples / 計測待ち";
        if (value && ExternalMonitoringEnabled) _ = PollExternalEnginesAsync();
    }

    private void InvalidateExternalResults()
    {
        _externalRevision++;
        _engineObservations.Clear();
        EngineComparisonText = "Awaiting samples / 計測待ち";
        EngineThroughputSeries = Array.Empty<LlmInspector.App.Controls.ChartSeries>();
        string text = !ExternalMonitoringEnabled ? "Disabled" : !IsMonitoring ? "Paused" : "Awaiting sample...";
        LlamaCppSummary = LmStudioSummary = StrataSummary = text;
    }

    private async void ExternalTimerTick(object? sender, EventArgs e) => await PollExternalEnginesAsync();

    private async Task PollExternalEnginesAsync()
    {
        if (_disposed || _externalBusy || !ExternalMonitoringEnabled || !IsMonitoring) return;
        _externalBusy = true;
        int revision = _externalRevision;
        var endpoints = new[] { LlamaCppEndpoint, LmStudioEndpoint, StrataEndpoint };
        var normalized = endpoints.Select(ExternalEngineMonitor.NormalizeEndpoint).ToArray();
        var kinds = new[] { ExternalEngineKind.LlamaCpp, ExternalEngineKind.LmStudio, ExternalEngineKind.Strata };
        try
        {
            async Task<(string Summary, ExternalEngineSnapshot? Snapshot)> Read(int i)
            {
                if (string.IsNullOrWhiteSpace(endpoints[i])) return ("Disabled (no URL)", null);
                if (normalized[i] is null) return ("Invalid URL: use http://127.0.0.1:PORT", null);
                if (normalized.Count(u => u == normalized[i]) > 1) return ("Duplicate endpoint: choose distinct ports", null);
                var snapshot = await _externalMonitor.PollAsync(kinds[i], endpoints[i], _externalLifetime.Token);
                return (FormatExternalSnapshot(snapshot), snapshot);
            }
            var summaries = await Task.WhenAll(Enumerable.Range(0, 3).Select(Read));
            if (_disposed || revision != _externalRevision || !IsMonitoring || !ExternalMonitoringEnabled) return;
            LlamaCppSummary = summaries[0].Summary;
            LmStudioSummary = summaries[1].Summary;
            StrataSummary = summaries[2].Summary;
            foreach (var result in summaries)
                if (result.Snapshot is { } sample) _engineObservations.Add(sample);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!_disposed && revision == _externalRevision)
            {
                _engineObservations.Clear();
                LlamaCppSummary = LmStudioSummary = StrataSummary = "Unavailable / monitoring error";
            }
        }
        finally { _externalBusy = false; }
    }

    private static string FormatExternalSnapshot(ExternalEngineSnapshot snapshot)
    {
        var lines = new List<string> { snapshot.Status, $"Sample: {snapshot.TimestampUtc.ToLocalTime():HH:mm:ss}" };
        if (snapshot.Models.Count > 0) lines.Add("Models: " + string.Join(", ", snapshot.Models.Take(12)));
        foreach (var metric in snapshot.Metrics.Take(32))
        {
            string tag = metric.Reliability switch
            {
                MetricReliability.Measured => "M", MetricReliability.Derived => "D", _ => "U"
            };
            lines.Add($"[{tag}] {metric.Note} ({metric.Target}): {metric.Format()}  |  {metric.Source}");
        }
        lines.AddRange(snapshot.Details.Take(16));
        return string.Join(Environment.NewLine, lines);
    }

    private void DisposeExternalEngines()
    {
        _externalTimer?.Stop();
        if (_externalTimer is not null) _externalTimer.Tick -= ExternalTimerTick;
        _externalLifetime.Cancel();
        _externalMonitor.Dispose();
        _externalLifetime.Dispose();
    }
}
