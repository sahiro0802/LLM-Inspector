namespace LlmInspector.Core.Metrics;

/// <summary>
/// Represents a metric value with full provenance, unit, target, and reliability metadata.
/// </summary>
public sealed record MetricValue<T>(
    T? Value,
    MetricReliability Reliability,
    string Source,
    DateTimeOffset TimestampUtc,
    string Unit,
    string Target,
    string? Note = null)
{
    public bool IsAvailable =>
        Reliability is MetricReliability.Measured
            or MetricReliability.Derived
            or MetricReliability.Estimated
            or MetricReliability.Stale;

    public static MetricValue<T> Measured(T value, string source, string unit, string target, DateTimeOffset? timestamp = null, string? note = null) =>
        new(value, MetricReliability.Measured, source, timestamp ?? DateTimeOffset.UtcNow, unit, target, note);

    public static MetricValue<T> Derived(T value, string source, string unit, string target, DateTimeOffset? timestamp = null, string? note = null) =>
        new(value, MetricReliability.Derived, source, timestamp ?? DateTimeOffset.UtcNow, unit, target, note);

    public static MetricValue<T> Estimated(T value, string source, string unit, string target, string note, DateTimeOffset? timestamp = null) =>
        new(value, MetricReliability.Estimated, source, timestamp ?? DateTimeOffset.UtcNow, unit, target, note);

    public static MetricValue<T> Unavailable(string source, string unit, string target, string? reason = null, DateTimeOffset? timestamp = null) =>
        new(default, MetricReliability.Unavailable, source, timestamp ?? DateTimeOffset.UtcNow, unit, target, reason);

    public MetricValue<T> AsStale(string? reason = null) =>
        this with
        {
            Reliability = MetricReliability.Stale,
            Note = reason ?? Note
        };

    public string Format(string format = "F1", string unavailableText = "Unavailable")
    {
        if (Reliability == MetricReliability.Unavailable || Value is null)
        {
            return unavailableText;
        }

        string formatted = Value switch
        {
            double d => d.ToString(format),
            float f => f.ToString(format),
            IFormattable formattable when !string.IsNullOrEmpty(format) => formattable.ToString(format, null),
            _ => Value.ToString() ?? unavailableText
        };

        return string.IsNullOrEmpty(Unit) ? formatted : $"{formatted} {Unit}";
    }
}
