using System.Diagnostics;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Platform.Windows;

public sealed class HardwareMonitorCoordinator : IHardwareMonitorCoordinator
{
    private readonly ICpuMonitor _cpuMonitor;
    private readonly IReadOnlyList<IGpuMonitor> _gpuMonitors;
    private readonly IMemoryMonitor _memoryMonitor;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private TimeSpan _samplingInterval = TimeSpan.FromMilliseconds(1000);
    private TimeSpan _prevAppCpuTime = TimeSpan.Zero;
    private DateTimeOffset _prevAppSampleTime = DateTimeOffset.MinValue;
    private bool _disposed;

    public event EventHandler<HardwareSnapshot>? SnapshotUpdated;

    public HardwareSnapshot? LatestSnapshot { get; private set; }

    public TimeSpan SamplingInterval
    {
        get => _samplingInterval;
        set
        {
            if (value.TotalMilliseconds < 100)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _samplingInterval = value;
        }
    }

    public bool IsRunning => _loopTask is { IsCompleted: false };

    public HardwareMonitorCoordinator(
        ICpuMonitor cpuMonitor,
        IEnumerable<IGpuMonitor> gpuMonitors,
        IMemoryMonitor memoryMonitor)
    {
        _cpuMonitor = cpuMonitor;
        _gpuMonitors = gpuMonitors.ToList();
        _memoryMonitor = memoryMonitor;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(ct), ct);
    }

    public void Stop()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            try
            {
                _loopTask?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore cancellation exceptions
            }
            _cts.Dispose();
            _cts = null;
            _loopTask = null;
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                HardwareSnapshot snapshot = await SampleOnceAsync(ct);
                LatestSnapshot = snapshot;
                SnapshotUpdated?.Invoke(this, snapshot);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep monitor alive on transient errors
            }

            // Avoid an immediate busy loop after an over-budget sample.
            TimeSpan delay = _samplingInterval - sw.Elapsed;
            if (delay < TimeSpan.FromMilliseconds(20))
                delay = _samplingInterval;
            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<HardwareSnapshot> SampleOnceAsync(CancellationToken cancellationToken = default)
    {
        Task<CpuSnapshot> cpuTask = _cpuMonitor.SampleAsync(cancellationToken);
        Task<MemorySnapshot> memTask = _memoryMonitor.SampleAsync(cancellationToken);
        var gpuTasks = _gpuMonitors
            .Where(g => g.IsAvailable)
            .Select(g => g.SampleAsync(cancellationToken))
            .ToArray();

        await Task.WhenAll(cpuTask, memTask);
        await Task.WhenAll(gpuTasks);

        var allGpus = new List<GpuSnapshot>();
        foreach (var t in gpuTasks)
        {
            allGpus.AddRange(await t);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        (MetricValue<double> appCpu, MetricValue<long> appRam, MetricValue<long> appPrivate) = SampleSelfProcess(now);

        var snapshot = new HardwareSnapshot(
            now,
            await cpuTask,
            allGpus,
            await memTask,
            appCpu,
            appRam,
            appPrivate);

        LatestSnapshot = snapshot;
        return snapshot;
    }

    private (MetricValue<double> Cpu, MetricValue<long> Ram, MetricValue<long> Private) SampleSelfProcess(DateTimeOffset now)
    {
        using Process self = Process.GetCurrentProcess();
        long ws = self.WorkingSet64;
        long priv = self.PrivateMemorySize64;
        TimeSpan cpuTime = self.TotalProcessorTime;

        MetricValue<double> cpuMetric;
        if (_prevAppSampleTime != DateTimeOffset.MinValue)
        {
            double wallMs = (now - _prevAppSampleTime).TotalMilliseconds;
            if (wallMs > 10)
            {
                double cpuMs = (cpuTime - _prevAppCpuTime).TotalMilliseconds;
                double pct = Math.Clamp((cpuMs / (wallMs * Environment.ProcessorCount)) * 100.0, 0.0, 100.0);
                cpuMetric = MetricValue<double>.Derived(pct, "Self Process.TotalProcessorTime", "%", "LLM Inspector", now);
            }
            else
            {
                cpuMetric = MetricValue<double>.Unavailable("Self Process.TotalProcessorTime", "%", "LLM Inspector", "Interval too short", now);
            }
        }
        else
        {
            cpuMetric = MetricValue<double>.Unavailable("Self Process.TotalProcessorTime", "%", "LLM Inspector", "Warming up first delta", now);
        }

        _prevAppCpuTime = cpuTime;
        _prevAppSampleTime = now;

        return (
            cpuMetric,
            MetricValue<long>.Measured(ws, "Self Process.WorkingSet64", "B", "LLM Inspector", now),
            MetricValue<long>.Measured(priv, "Self Process.PrivateMemorySize64", "B", "LLM Inspector", now));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Stop();
        _cpuMonitor.Dispose();
        _memoryMonitor.Dispose();
        foreach (IGpuMonitor gpu in _gpuMonitors)
        {
            gpu.Dispose();
        }
    }
}
