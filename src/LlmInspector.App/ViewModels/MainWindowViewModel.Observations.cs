using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LlmInspector.App.Controls;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Engines;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly EngineObservations _engineObservations = new();
    private readonly LoadDiagnostics _loadDiagnostics = new();
    private InferenceHistoryEntry? _lastOllamaCompletion;
    [ObservableProperty] private IReadOnlyList<ChartSeries> _engineThroughputSeries = Array.Empty<ChartSeries>();
    [ObservableProperty] private string _engineThroughputScaleText = "120 s | tok/s: 0 - 20";
    [ObservableProperty] private string _engineComparisonText = "Awaiting samples / 計測待ち";
    [ObservableProperty] private string _loadDiagnosisText = "Awaiting samples / 計測待ち";

    private void UpdateObservationUi(HardwareSnapshot hw)
    {
        if (_disposed || !IsMonitoring) return;
        var end = hw.TimestampUtc;
        _loadDiagnostics.Add(LoadObservation.From(hw));
        var hints = _loadDiagnostics.Evaluate(end);
        LoadDiagnosisText = string.Join(Environment.NewLine, hints.Select(h => h switch
        {
            LoadHint.HighVram => "VRAM ≥95%: check model placement / VRAM配置・コンテキスト設定を確認",
            LoadHint.HighRam => "RAM ≥90%: check paging and other processes / ページング・他プロセスを確認",
            LoadHint.HighCpuLowGpu => "CPU ≥80%, GPU ≤40%: investigate CPU work, offload or other processes / CPU処理・オフロード・他プロセスを確認",
            LoadHint.HighGpu => "GPU ≥90%: sustained GPU activity; check clocks, power and throughput / GPU高負荷、クロック・電力・速度を確認",
            LoadHint.NoSustainedPattern => "No threshold pattern detected; not proof of no bottleneck / 閾値パターン未検出（律速なしとは限らない）",
            _ => "Insufficient fresh data / 新しい計測データが不足"
        }));
        var ollama = _chartTimeline.GetWindow(end).Select(f => new ChartPoint(f.TimestampUtc, f.TokensPerSecond, f.RequestId)).ToArray();
        var strata = ExternalMonitoringEnabled ? _engineObservations.StrataWindow(end) : Array.Empty<ChartPoint>();
        double peak = ollama.Concat(strata).Where(p => double.IsFinite(p.Value)).Select(p => p.Value).DefaultIfEmpty(0).Max();
        double scale = Math.Max(20, Math.Ceiling(peak));
        EngineThroughputSeries = [
            new ChartSeries("Ollama proxy single request (estimated)", ollama, Color.FromRgb(245, 158, 11), scale, end),
            new ChartSeries("Strata engine live", strata, Color.FromRgb(168, 85, 247), scale, end)
        ];
        EngineThroughputScaleText = $"120 s | tok/s: 0 - {scale:F0}";
        string External(ExternalEngineKind kind, string key)
        {
            var m = ExternalMonitoringEnabled ? _engineObservations.Get(kind, key, end) : null;
            return m is null ? "Unavailable" : $"{m.Format()} {m.Reliability.ToShortTag()} @ {m.TimestampUtc.ToLocalTime():HH:mm:ss}";
        }
        var (live, _) = ChartTimeline.SampleInference(_proxyService.IsRunning, _proxyService.ActiveRequests, end);
        var last = _lastOllamaCompletion;
        string lastText = last is { FinalState: InferenceExecutionState.Completed } && last.AverageTokensPerSec.IsAvailable
            ? $"{last.AverageTokensPerSec.Format()} {last.AverageTokensPerSec.Reliability.ToShortTag()} @ {last.CompletedAtUtc.ToLocalTime():HH:mm:ss}"
            : "Unavailable";
        string strataLive = _engineObservations.Get(ExternalEngineKind.Strata, "vllm:num_requests_running", end) is { Value: > 0 }
            ? External(ExternalEngineKind.Strata, "strata:live_tok_s") : "Unavailable (no confirmed active request)";
        EngineComparisonText = string.Join(Environment.NewLine, new[] {
            $"Ollama | proxy single-request live: {(double.IsFinite(live) ? $"{live:F1} tok/s [E]" : "Unavailable")}",
            $"Ollama | last completed request: {lastText}",
            $"llama.cpp | server generation average: {External(ExternalEngineKind.LlamaCpp, "llamacpp:predicted_tokens_seconds")}",
            $"llama.cpp | server prompt average: {External(ExternalEngineKind.LlamaCpp, "llamacpp:prompt_tokens_seconds")}",
            "LM Studio | throughput: Unavailable (model-list API)",
            $"Strata | engine live: {strataLive}",
            $"Strata | last request decode: {External(ExternalEngineKind.Strata, "strata:last_decode_tok_s")}",
            $"Strata | engine live prefill: {External(ExternalEngineKind.Strata, "strata:live_prefill_tok_s_mean")}"
        });
    }
}
