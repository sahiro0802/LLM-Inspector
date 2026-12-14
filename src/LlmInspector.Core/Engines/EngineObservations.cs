using LlmInspector.Core.Collections;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Core.Engines;

/// <summary>Observations, not a controlled benchmark. Never substitutes averages for live rates.</summary>
public sealed class EngineObservations
{
    private readonly Dictionary<ExternalEngineKind, ExternalEngineSnapshot> _latest = new();
    private readonly RingBuffer<ChartPoint> _strata = new(128);
    private DateTimeOffset? _lastStrata;
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(7);

    public void Clear()
    {
        _latest.Clear();
        _strata.Clear();
        _lastStrata = null;
    }

    public void Add(ExternalEngineSnapshot snapshot)
    {
        if (_latest.TryGetValue(snapshot.Engine, out var old) && old.TimestampUtc >= snapshot.TimestampUtc) return;
        _latest[snapshot.Engine] = snapshot;
        if (snapshot.Engine != ExternalEngineKind.Strata) return;
        if (_lastStrata.HasValue && snapshot.TimestampUtc <= _lastStrata.Value) return;
        _lastStrata = snapshot.TimestampUtc;
        var speed = Find(snapshot, "strata:live_tok_s", snapshot.TimestampUtc);
        // Only plot engine live throughput during known active requests. Not a per-request rate.
        var running = Find(snapshot, "vllm:num_requests_running", snapshot.TimestampUtc);
        _strata.Add(new ChartPoint(snapshot.TimestampUtc, speed is not null && running is { Value: > 0 }
            ? speed.Value : double.NaN));
    }

    public static MetricValue<double>? Find(ExternalEngineSnapshot snapshot, string key, DateTimeOffset now)
    {
        if (now < snapshot.TimestampUtc || now - snapshot.TimestampUtc > Freshness) return null;
        return snapshot.Metrics.FirstOrDefault(m => m.Source == "/metrics: " + key &&
            m.IsAvailable && m.Reliability != MetricReliability.Stale &&
            double.IsFinite(m.Value) && m.Value >= 0 && m.TimestampUtc <= now && now - m.TimestampUtc <= Freshness);
    }

    public MetricValue<double>? Get(ExternalEngineKind kind, string key, DateTimeOffset now) =>
        _latest.TryGetValue(kind, out var snapshot) ? Find(snapshot, key, now) : null;

    public ChartPoint[] StrataWindow(DateTimeOffset end) => _strata.ToArray()
        .Where(p => p.TimestampUtc <= end && p.TimestampUtc >= end.AddSeconds(-ChartTimeline.WindowSeconds)).ToArray();
}

public readonly record struct LoadObservation(DateTimeOffset TimestampUtc, double Cpu, double Gpu, double Vram, double Ram)
{
    public static LoadObservation From(HardwareSnapshot snapshot)
    {
        static double Pct(MetricValue<double>? metric) => metric is { IsAvailable: true, Reliability: not MetricReliability.Stale }
            && double.IsFinite(metric.Value) && metric.Value >= 0 && metric.Value <= 100 ? metric.Value : double.NaN;
        static double Ratio(MetricValue<long>? used, MetricValue<long>? total) =>
            used is { IsAvailable: true, Reliability: not MetricReliability.Stale } && total is { IsAvailable: true, Reliability: not MetricReliability.Stale }
            && total.Value > 0 && used.Value >= 0 && used.Value <= total.Value ? (double)used.Value / total.Value * 100 : double.NaN;
        // Do not guess which GPU an engine uses on a multi-GPU host.
        var gpu = snapshot.Gpus.Count == 1 ? snapshot.Gpus[0] : null;
        return new(snapshot.TimestampUtc, Pct(snapshot.Cpu.TotalUtilizationPercent), Pct(gpu?.GpuUtilizationPercent),
            Ratio(gpu?.VramUsedBytes, gpu?.VramTotalBytes), Ratio(snapshot.Memory.UsedBytes, snapshot.Memory.TotalBytes));
    }
}

public enum LoadHint { InsufficientSamples, HighVram, HighRam, HighCpuLowGpu, HighGpu, NoSustainedPattern }

/// <summary>Conservative host-level hints, not attribution or a confirmed bottleneck.</summary>
public sealed class LoadDiagnostics
{
    private readonly RingBuffer<LoadObservation> _samples = new(128);
    private DateTimeOffset? _last;
    public void Clear() { _samples.Clear(); _last = null; }
    public void Add(LoadObservation sample)
    {
        if (_last.HasValue && sample.TimestampUtc <= _last.Value) return;
        _samples.Add(sample);
        _last = sample.TimestampUtc;
    }

    public IReadOnlyList<LoadHint> Evaluate(DateTimeOffset now)
    {
        var points = _samples.ToArray().Where(p => p.TimestampUtc <= now && p.TimestampUtc >= now.AddSeconds(-12)).ToArray();
        if (points.Length < 3 || (points[^1].TimestampUtc - points[0].TimestampUtc).TotalSeconds < 6 ||
            now - points[^1].TimestampUtc > TimeSpan.FromSeconds(4)) return [LoadHint.InsufficientSamples];
        for (int i = 1; i < points.Length; i++)
            if (points[i].TimestampUtc - points[i - 1].TimestampUtc > TimeSpan.FromSeconds(5)) return [LoadHint.InsufficientSamples];
        // Require enough valid data for each rule; missing values never count as zero.
        bool anyRuleEvaluable = false;
        bool Sustained(Func<LoadObservation, bool> valid, Func<LoadObservation, bool> predicate)
        {
            var known = points.Where(valid).ToArray();
            bool enough = known.Length >= 3 && known.Length >= Math.Ceiling(points.Length * .8) &&
                (known[^1].TimestampUtc - known[0].TimestampUtc).TotalSeconds >= 6;
            anyRuleEvaluable |= enough;
            return enough && known.Count(predicate) >= Math.Ceiling(known.Length * .8);
        }
        static bool Known(double v) => double.IsFinite(v) && v >= 0 && v <= 100;
        var hints = new List<LoadHint>();
        if (Sustained(p => Known(p.Vram), p => p.Vram >= 95)) hints.Add(LoadHint.HighVram);
        if (Sustained(p => Known(p.Ram), p => p.Ram >= 90)) hints.Add(LoadHint.HighRam);
        if (Sustained(p => Known(p.Cpu) && Known(p.Gpu), p => p.Cpu >= 80 && p.Gpu <= 40)) hints.Add(LoadHint.HighCpuLowGpu);
        if (Sustained(p => Known(p.Gpu), p => p.Gpu >= 90)) hints.Add(LoadHint.HighGpu);
        if (hints.Count == 0) hints.Add(anyRuleEvaluable
            ? LoadHint.NoSustainedPattern : LoadHint.InsufficientSamples);
        return hints;
    }
}
