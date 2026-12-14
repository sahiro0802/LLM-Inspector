using LlmInspector.Core.Engines;
using LlmInspector.Core.Metrics;
using Xunit;

namespace LlmInspector.Tests;

public sealed class EngineObservationTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    private static ExternalEngineSnapshot Strata(DateTimeOffset time, double speed, double? running)
    {
        var metrics = new List<MetricValue<double>> { MetricValue<double>.Measured(speed, "/metrics: strata:live_tok_s", "tok/s", "Strata", time) };
        if (running.HasValue) metrics.Add(MetricValue<double>.Measured(running.Value, "/metrics: vllm:num_requests_running", "requests", "Strata", time));
        return new(ExternalEngineKind.Strata, time, "OK", [], metrics, []);
    }
    [Fact]
    public void StrataPlotsOnlyKnownActiveRequestsAndKeepsGap()
    {
        var o = new EngineObservations();
        o.Add(Strata(T, 20, 1)); o.Add(Strata(T.AddSeconds(3), 20, 0)); o.Add(Strata(T.AddSeconds(6), 20, null));
        var p = o.StrataWindow(T.AddSeconds(6));
        Assert.Equal(3, p.Length); Assert.Equal(20d, p[0].Value); Assert.True(double.IsNaN(p[1].Value)); Assert.True(double.IsNaN(p[2].Value));
    }
    [Fact]
    public void RejectsFutureStaleAndInvalidObservations()
    {
        var o = new EngineObservations(); o.Add(Strata(T, 20, 1));
        Assert.Null(o.Get(ExternalEngineKind.Strata, "strata:live_tok_s", T.AddSeconds(-1)));
        Assert.NotNull(o.Get(ExternalEngineKind.Strata, "strata:live_tok_s", T.AddSeconds(7)));
        Assert.Null(o.Get(ExternalEngineKind.Strata, "strata:live_tok_s", T.AddSeconds(8)));
        o.Add(Strata(T.AddSeconds(9), double.NaN, 1)); Assert.Null(o.Get(ExternalEngineKind.Strata, "strata:live_tok_s", T.AddSeconds(9)));
    }
    [Fact]
    public void IgnoresOutOfOrderAndClearsOnConfigurationChange()
    {
        var o = new EngineObservations(); o.Add(Strata(T.AddSeconds(3), 30, 1)); o.Add(Strata(T, 10, 1));
        Assert.Single(o.StrataWindow(T.AddSeconds(3))); Assert.Equal(30d, o.Get(ExternalEngineKind.Strata, "strata:live_tok_s", T.AddSeconds(3))!.Value);
        o.Clear(); Assert.Empty(o.StrataWindow(T.AddSeconds(3))); Assert.Null(o.Get(ExternalEngineKind.Strata, "strata:live_tok_s", T.AddSeconds(3)));
    }
    [Fact]
    public void ServerAverageNeverEntersLiveGraph()
    {
        var o = new EngineObservations();
        o.Add(new(ExternalEngineKind.LlamaCpp, T, "OK", [], [MetricValue<double>.Measured(200, "/metrics: llamacpp:predicted_tokens_seconds", "tok/s", "llama.cpp", T)], []));
        Assert.Empty(o.StrataWindow(T)); Assert.Equal(200d, o.Get(ExternalEngineKind.LlamaCpp, "llamacpp:predicted_tokens_seconds", T)!.Value);
    }
    [Fact]
    public void SustainedMemoryAndCpuPatternsProduceOnlyHints()
    {
        var d = new LoadDiagnostics();
        for (int i = 0; i <= 10; i++) d.Add(new(T.AddSeconds(i), 85, 30, 98, 93));
        var h = d.Evaluate(T.AddSeconds(10));
        Assert.Contains(LoadHint.HighCpuLowGpu, h); Assert.Contains(LoadHint.HighVram, h); Assert.Contains(LoadHint.HighRam, h); Assert.DoesNotContain(LoadHint.HighGpu, h);
    }
    [Fact]
    public void OneSpikeDoesNotTriggerSustainedPattern()
    {
        var d = new LoadDiagnostics();
        for (int i = 0; i <= 10; i++) d.Add(new(T.AddSeconds(i), 30, i == 10 ? 99 : 20, 40, 50));
        Assert.Equal(LoadHint.NoSustainedPattern, Assert.Single(d.Evaluate(T.AddSeconds(10))));
    }
    [Fact]
    public void UnknownGpuDoesNotBecomeZeroAndUnknownDataIsInsufficient()
    {
        var d = new LoadDiagnostics();
        for (int i = 0; i <= 10; i++) d.Add(new(T.AddSeconds(i), 95, double.NaN, double.NaN, double.NaN));
        Assert.Equal(LoadHint.InsufficientSamples, Assert.Single(d.Evaluate(T.AddSeconds(10))));
    }
    [Fact]
    public void RejectsSparseOldOrResetDiagnosticHistory()
    {
        var d = new LoadDiagnostics(); d.Add(new(T, 99, 10, 99, 99)); d.Add(new(T.AddSeconds(6), 99, 10, 99, 99)); d.Add(new(T.AddSeconds(12), 99, 10, 99, 99));
        Assert.Equal(LoadHint.InsufficientSamples, Assert.Single(d.Evaluate(T.AddSeconds(12))));
        Assert.Equal(LoadHint.InsufficientSamples, Assert.Single(d.Evaluate(T.AddSeconds(30))));
        d.Clear(); Assert.Equal(LoadHint.InsufficientSamples, Assert.Single(d.Evaluate(T.AddSeconds(12))));
    }
}
