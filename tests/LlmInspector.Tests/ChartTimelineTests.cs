using LlmInspector.Core.Collections;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using Xunit;

namespace LlmInspector.Tests;

public sealed class ChartTimelineTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch.AddDays(1);
    private static ChartFrame Frame(double seconds) => new(T.AddSeconds(seconds), 10, 20, 30, double.NaN, null);

    [Fact]
    public void WindowUsesElapsedTimeInsteadOfSampleIndex()
    {
        var timeline = new ChartTimeline();
        foreach (double seconds in new[] { 0.0, 0.25, 2.0, 120.0, 121.0 })
            Assert.True(timeline.TryAdd(Frame(seconds)));
        var end = T.AddSeconds(121);
        var frames = timeline.GetWindow(end);
        Assert.Equal(3, frames.Length);
        Assert.Equal(1.0 / 120, ChartTimeline.XFraction(frames[0].TimestampUtc, end), 10);
        Assert.Equal(1.0, ChartTimeline.XFraction(frames[^1].TimestampUtc, end));
    }

    [Fact]
    public void DuplicateAndOlderFramesAreIgnoredAndCapacityIsBounded()
    {
        var timeline = new ChartTimeline();
        Assert.True(timeline.TryAdd(Frame(0)));
        Assert.False(timeline.TryAdd(Frame(0)));
        Assert.False(timeline.TryAdd(Frame(-1)));
        for (int i = 1; i <= 1500; i++) Assert.True(timeline.TryAdd(Frame(i / 100.0)));
        Assert.Equal(1024, timeline.GetWindow(T.AddSeconds(15)).Length);
    }

    [Fact]
    public void MissingDataLongGapsAndRequestChangesBreakLines()
    {
        var first = new ChartPoint(T, 10, "r1");
        Assert.True(ChartTimeline.CanConnect(first, new(T.AddSeconds(1), 20, "r1")));
        Assert.False(ChartTimeline.CanConnect(first, new(T.AddSeconds(6), 20, "r1")));
        Assert.False(ChartTimeline.CanConnect(first, new(T.AddSeconds(1), double.NaN, "r1")));
        Assert.False(ChartTimeline.CanConnect(first, new(T.AddSeconds(1), 20, "r2")));
    }

    [Fact]
    public void InferenceSamplingExcludesFinalStaleAndAmbiguousRates()
    {
        var speed = MetricValue<double>.Estimated(12, "test", "tok/s", "r1", "test", T);
        var unknown = MetricValue<double>.Unavailable("test", "", "r1");
        var tokens = MetricValue<int>.Unavailable("test", "tokens", "r1");
        var request = new InferenceTelemetrySnapshot("r1", "model", "/api/generate",
            InferenceExecutionState.Generating, T, null, speed, unknown, unknown, unknown,
            tokens, tokens, unknown, unknown, unknown, unknown, true, null);
        Assert.Equal(12, ChartTimeline.SampleInference(true, [request], T.AddSeconds(1)).Speed);
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(false, [request], T).Speed));
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(true, [], T).Speed));
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(true, [request, request], T).Speed));
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(true, [request], T.AddSeconds(3)).Speed));
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(true, [request], T.AddSeconds(-1)).Speed));
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(true,
            [request with { State = InferenceExecutionState.Completed }], T).Speed));
        Assert.True(double.IsNaN(ChartTimeline.SampleInference(true,
            [request with { CurrentTokensPerSec = speed.AsStale() }], T).Speed));
    }
}
