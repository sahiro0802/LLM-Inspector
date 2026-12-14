using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Core.Collections;

public readonly record struct ChartFrame(DateTimeOffset TimestampUtc, double CpuPercent,
    double GpuPercent, double VramPercent, double TokensPerSecond, string? RequestId);

public readonly record struct ChartPoint(DateTimeOffset TimestampUtc, double Value, string? SegmentId = null);

/// <summary>Fixed-size history on a shared hardware sampling timeline.</summary>
public sealed class ChartTimeline
{
    public const int WindowSeconds = 120;
    public const int MaxGapSeconds = 5;
    private readonly RingBuffer<ChartFrame> _frames = new(1024);
    private DateTimeOffset? _last;

    // Called on the UI thread. Ignore duplicate or out-of-order snapshots.
    public bool TryAdd(ChartFrame frame)
    {
        if (_last.HasValue && frame.TimestampUtc <= _last.Value)
            return false;
        _frames.Add(frame);
        _last = frame.TimestampUtc;
        return true;
    }

    public ChartFrame[] GetWindow(DateTimeOffset endUtc) => _frames.ToArray()
        .Where(f => f.TimestampUtc >= endUtc.AddSeconds(-WindowSeconds) && f.TimestampUtc <= endUtc)
        .ToArray();

    public static double XFraction(DateTimeOffset sampleUtc, DateTimeOffset endUtc) =>
        1.0 + (sampleUtc - endUtc).TotalSeconds / WindowSeconds;

    public static bool CanConnect(ChartPoint previous, ChartPoint current) =>
        double.IsFinite(previous.Value) && double.IsFinite(current.Value) &&
        previous.SegmentId == current.SegmentId && current.TimestampUtc > previous.TimestampUtc &&
        (current.TimestampUtc - previous.TimestampUtc).TotalSeconds <= MaxGapSeconds;

    // Do not confuse proxy activity with all engine activity, or final averages with live speed.
    public static (double Speed, string? RequestId) SampleInference(bool proxyRunning,
        IReadOnlyList<InferenceTelemetrySnapshot> requests, DateTimeOffset sampleUtc)
    {
        if (!proxyRunning || requests.Count != 1)
            return (double.NaN, null);
        var request = requests[0];
        var speed = request.CurrentTokensPerSec;
        var age = sampleUtc - speed.TimestampUtc;
        if (request.State != InferenceExecutionState.Generating || !speed.IsAvailable ||
            speed.Reliability == MetricReliability.Stale || !double.IsFinite(speed.Value) ||
            speed.Value < 0 || age < TimeSpan.Zero || age > TimeSpan.FromSeconds(2))
            return (double.NaN, null);
        return (speed.Value, request.RequestId);
    }
}
