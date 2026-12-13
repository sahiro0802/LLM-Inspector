using LlmInspector.Core.Metrics;

namespace LlmInspector.App.ViewModels;

public sealed record MetricTileDisplay(
    string Label,
    string ValueText,
    string ReliabilityTag,
    string ReliabilityLabel,
    string SourceTooltip);

public sealed record GpuCardDisplay(
    int Index,
    string Name,
    string Vendor,
    string UtilizationText,
    string UtilizationTag,
    string VramText,
    string VramTag,
    string MemCtrlText,
    string MemCtrlTag,
    string TempText,
    string TempTag,
    string PowerText,
    string PowerTag,
    string ClocksText,
    string ClocksTag,
    string PcieThroughputText,
    string PcieLinkText,
    string FanText,
    IReadOnlyList<ProcessRowDisplay> Processes);

public sealed record ProcessRowDisplay(
    int Pid,
    string Name,
    string CpuOrEngineText,
    string MemoryOrVramText,
    string Tag,
    bool IsOllama);

public sealed record ModelPlacementRowDisplay(
    string ModelName,
    string LoadState,
    string Summary,
    string ParamsAndArch,
    string Quantization,
    string ModelSizeText,
    string GpuMemoryText,
    string CpuEstText,
    string VramRatioText,
    string LayerOffloadText,
    string ContextText,
    string KvCacheText,
    string ProvenanceNote);

public sealed record ActiveRequestRowDisplay(
    string RequestId,
    string ModelName,
    string State,
    string CurrentTokSec,
    string AvgTokSec,
    string MaxTokSec,
    string PromptTokSec,
    string TokensText,
    string TtftText,
    string FirstVisibleText,
    string LoadDurationText,
    string TotalDurationText,
    string ReliabilityTag);

public sealed record HistoryRowDisplay(
    string RequestId,
    string ModelName,
    string FinalState,
    string StartedLocal,
    string InputTokens,
    string OutputTokens,
    string AvgTokSec,
    string PromptTokSec,
    string TtftMs,
    string FirstVisibleMs,
    string TotalMs,
    string ErrorText);

public static class MetricFormatHelpers
{
    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        }
        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        }
        if (bytes >= 1024L)
        {
            return $"{bytes / 1024.0:F1} KB";
        }
        return $"{bytes} B";
    }

    public static string FormatMetricBytes(MetricValue<long> m) =>
        m.IsAvailable ? FormatBytes(m.Value) : "Unavailable";

    public static string FormatMetricDouble(MetricValue<double> m, string fmt = "F1") =>
        m.IsAvailable ? (string.IsNullOrEmpty(m.Unit) ? m.Value.ToString(fmt) : $"{m.Value.ToString(fmt)} {m.Unit}") : "Unavailable";

    public static string FormatMetricInt(MetricValue<int> m) =>
        m.IsAvailable ? (string.IsNullOrEmpty(m.Unit) ? m.Value.ToString() : $"{m.Value} {m.Unit}") : "Unavailable";

    public static string BuildTooltip<T>(MetricValue<T> m) =>
        $"{m.Reliability} | Source: {m.Source} | Target: {m.Target}" +
        (string.IsNullOrEmpty(m.Note) ? "" : $"\n{m.Note}");
}
