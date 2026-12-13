namespace LlmInspector.Core.Metrics;

/// <summary>
/// Data reliability classification required for every metric exposed by LLM Inspector.
/// </summary>
public enum MetricReliability
{
    /// <summary>Directly measured from OS counter, NVML, or official API.</summary>
    Measured,

    /// <summary>Deterministically calculated from measured values.</summary>
    Derived,

    /// <summary>Estimated using heuristics, tokenizers, or log parsing.</summary>
    Estimated,

    /// <summary>Cannot be obtained on this platform, driver, or privilege level.</summary>
    Unavailable,

    /// <summary>Previously obtained value that has stopped updating.</summary>
    Stale
}

public static class MetricReliabilityExtensions
{
    public static string ToShortTag(this MetricReliability reliability) => reliability switch
    {
        MetricReliability.Measured => "[M]",
        MetricReliability.Derived => "[D]",
        MetricReliability.Estimated => "[E]",
        MetricReliability.Unavailable => "[U]",
        MetricReliability.Stale => "[S]",
        _ => "[?]"
    };

    public static string ToDisplayLabel(this MetricReliability reliability, bool japanese = false) =>
        (reliability, japanese) switch
        {
            (MetricReliability.Measured, false) => "Measured",
            (MetricReliability.Measured, true) => "実測 (Measured)",
            (MetricReliability.Derived, false) => "Derived",
            (MetricReliability.Derived, true) => "算出 (Derived)",
            (MetricReliability.Estimated, false) => "Estimated",
            (MetricReliability.Estimated, true) => "推定 (Estimated)",
            (MetricReliability.Unavailable, false) => "Unavailable",
            (MetricReliability.Unavailable, true) => "取得不可 (Unavailable)",
            (MetricReliability.Stale, false) => "Stale",
            (MetricReliability.Stale, true) => "更新停止 (Stale)",
            _ => reliability.ToString()
        };
}
