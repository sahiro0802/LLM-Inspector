using System.Diagnostics;
using System.Runtime.Versioning;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using Microsoft.Win32;

namespace LlmInspector.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsCpuMonitor : ICpuMonitor
{
    private readonly string _cpuName;
    private readonly double _baseClockMHz;
    private readonly int _physicalCores;
    private readonly int _logicalProcessors;

    private PerformanceCounter? _totalCpuCounter;
    private PerformanceCounter? _perfPercentCounter;
    private readonly List<(string InstanceName, PerformanceCounter Counter)> _coreCounters = new();
    private PerformanceCounter? _thermalCounter;
    private bool _thermalUnavailable;
    private bool _countersInitialized;

    private readonly Dictionary<int, (TimeSpan TotalTime, DateTimeOffset SampleTime, string Name)> _prevProcessTimes = new();
    private IReadOnlyList<CpuProcessUsage> _cachedProcesses = Array.Empty<CpuProcessUsage>();
    private DateTimeOffset _lastProcessSampleUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public WindowsCpuMonitor()
    {
        _logicalProcessors = Environment.ProcessorCount;
        (_cpuName, _baseClockMHz) = ReadCpuInfoFromRegistry();
        _physicalCores = DetectPhysicalCoreCount() ?? Math.Max(1, _logicalProcessors / 2);
    }

    public Task<CpuSnapshot> SampleAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureCountersInitialized();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        MetricValue<double> totalUtil;
        if (_totalCpuCounter is not null)
        {
            try
            {
                double val = Math.Clamp(_totalCpuCounter.NextValue(), 0.0, 100.0);
                totalUtil = MetricValue<double>.Measured(val, "Windows PerformanceCounter (Processor Information)", "%", _cpuName, now);
            }
            catch
            {
                totalUtil = MetricValue<double>.Unavailable("Windows PerformanceCounter", "%", _cpuName, "Counter read failed", now);
            }
        }
        else
        {
            totalUtil = MetricValue<double>.Unavailable("Windows PerformanceCounter", "%", _cpuName, "Counter unavailable", now);
        }

        var coreUtils = new List<MetricValue<double>>(_coreCounters.Count);
        foreach ((string instance, PerformanceCounter counter) in _coreCounters)
        {
            try
            {
                double val = Math.Clamp(counter.NextValue(), 0.0, 100.0);
                coreUtils.Add(MetricValue<double>.Measured(val, "Windows PerformanceCounter", "%", $"Core {instance}", now));
            }
            catch
            {
                coreUtils.Add(MetricValue<double>.Unavailable("Windows PerformanceCounter", "%", $"Core {instance}", "Counter read failed", now));
            }
        }

        MetricValue<double> clockMetric;
        if (_perfPercentCounter is not null && _baseClockMHz > 0)
        {
            try
            {
                double perfPct = _perfPercentCounter.NextValue();
                double clock = _baseClockMHz * (perfPct / 100.0);
                clockMetric = MetricValue<double>.Derived(clock, "Registry BaseMHz * % Processor Performance", "MHz", _cpuName, now,
                    "Derived from base clock and Windows Processor Performance counter.");
            }
            catch
            {
                clockMetric = MetricValue<double>.Unavailable("Windows PerformanceCounter", "MHz", _cpuName, "Counter read failed", now);
            }
        }
        else
        {
            clockMetric = MetricValue<double>.Unavailable("Windows PerformanceCounter", "MHz", _cpuName, "Processor Performance counter unavailable", now);
        }

        MetricValue<double> tempMetric = SampleTemperature(now);
        if ((now - _lastProcessSampleUtc).TotalSeconds >= 3.0 || _cachedProcesses.Count == 0)
        {
            _cachedProcesses = SampleProcesses(now);
            _lastProcessSampleUtc = now;
        }
        IReadOnlyList<CpuProcessUsage> processes = _cachedProcesses;

        var snapshot = new CpuSnapshot(
            now,
            MetricValue<string>.Measured(_cpuName, "Windows Registry", "", "CPU", now),
            _physicalCores,
            _logicalProcessors,
            totalUtil,
            coreUtils,
            clockMetric,
            tempMetric,
            processes);

        return Task.FromResult(snapshot);
    }

    private void EnsureCountersInitialized()
    {
        if (_countersInitialized)
        {
            return;
        }

        _countersInitialized = true;
        try
        {
            var category = new PerformanceCounterCategory("Processor Information");
            string[] instances = category.GetInstanceNames();

            if (instances.Contains("_Total"))
            {
                _totalCpuCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                _ = _totalCpuCounter.NextValue();

                try
                {
                    _perfPercentCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                    _ = _perfPercentCounter.NextValue();
                }
                catch
                {
                    _perfPercentCounter?.Dispose();
                    _perfPercentCounter = null;
                }
            }

            foreach (string inst in instances
                .Where(i => !string.Equals(i, "_Total", StringComparison.OrdinalIgnoreCase) && !i.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i, StringComparer.Ordinal))
            {
                try
                {
                    var counter = new PerformanceCounter("Processor Information", "% Processor Utility", inst, true);
                    _ = counter.NextValue();
                    _coreCounters.Add((inst, counter));
                }
                catch
                {
                    // Skip invalid instance
                }
            }
        }
        catch
        {
            // Fallback to Processor category if Processor Information is unavailable
            try
            {
                _totalCpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                _ = _totalCpuCounter.NextValue();
            }
            catch
            {
                _totalCpuCounter = null;
            }
        }

        TryInitThermalCounter();
    }

    private void TryInitThermalCounter()
    {
        if (_thermalUnavailable)
        {
            return;
        }

        try
        {
            if (PerformanceCounterCategory.Exists("Thermal Zone Information"))
            {
                var cat = new PerformanceCounterCategory("Thermal Zone Information");
                string[] instances = cat.GetInstanceNames();
                if (instances.Length > 0)
                {
                    _thermalCounter = new PerformanceCounter("Thermal Zone Information", "Temperature", instances[0], true);
                    _ = _thermalCounter.NextValue();
                    return;
                }
            }
        }
        catch
        {
            // Non-admin or unsupported motherboard ACPI thermal zone
        }

        _thermalUnavailable = true;
    }

    private MetricValue<double> SampleTemperature(DateTimeOffset now)
    {
        if (_thermalUnavailable || _thermalCounter is null)
        {
            return MetricValue<double>.Unavailable(
                "Windows Thermal Zone",
                "°C",
                _cpuName,
                "Not exposed without kernel/admin sensor driver on Windows 11",
                now);
        }

        try
        {
            double kelvin = _thermalCounter.NextValue();
            if (kelvin <= 0)
            {
                _thermalUnavailable = true;
                return MetricValue<double>.Unavailable("Windows Thermal Zone", "°C", _cpuName, "Sensor returned 0 K", now);
            }

            double celsius = kelvin > 200 ? kelvin - 273.15 : kelvin;
            return MetricValue<double>.Measured(celsius, "Windows Thermal Zone", "°C", _cpuName, now);
        }
        catch
        {
            _thermalUnavailable = true;
            return MetricValue<double>.Unavailable("Windows Thermal Zone", "°C", _cpuName, "Sensor read failed", now);
        }
    }

    private IReadOnlyList<CpuProcessUsage> SampleProcesses(DateTimeOffset now)
    {
        var results = new List<CpuProcessUsage>();
        var currentPids = new HashSet<int>();
        Process[] procs = Process.GetProcesses();

        foreach (Process proc in procs)
        {
            try
            {
                int pid = proc.Id;
                if (pid == 0)
                {
                    continue;
                }

                currentPids.Add(pid);
                string name = proc.ProcessName;
                TimeSpan totalTime = proc.TotalProcessorTime;
                long workingSet = proc.WorkingSet64;
                bool isOllama = IsOllamaProcess(name);

                double cpuPct = 0.0;
                bool hasDelta = false;
                if (_prevProcessTimes.TryGetValue(pid, out var prev))
                {
                    double wallMs = (now - prev.SampleTime).TotalMilliseconds;
                    if (wallMs > 10)
                    {
                        double cpuMs = (totalTime - prev.TotalTime).TotalMilliseconds;
                        cpuPct = Math.Clamp((cpuMs / (wallMs * _logicalProcessors)) * 100.0, 0.0, 100.0);
                        hasDelta = true;
                    }
                }

                _prevProcessTimes[pid] = (totalTime, now, name);

                if (hasDelta && (cpuPct >= 0.05 || isOllama))
                {
                    results.Add(new CpuProcessUsage(
                        pid,
                        name,
                        MetricValue<double>.Derived(cpuPct, "Process.TotalProcessorTime delta", "%", $"{name} ({pid})", now),
                        MetricValue<long>.Measured(workingSet, "Process.WorkingSet64", "B", $"{name} ({pid})", now),
                        isOllama));
                }
            }
            catch
            {
                // Access denied or process exited
            }
            finally
            {
                proc.Dispose();
            }
        }

        // Remove exited PIDs
        foreach (int pid in _prevProcessTimes.Keys.Where(k => !currentPids.Contains(k)).ToList())
        {
            _prevProcessTimes.Remove(pid);
        }

        return results
            .OrderByDescending(p => p.IsOllamaRelated)
            .ThenByDescending(p => p.CpuPercent.Value)
            .Take(15)
            .ToList();
    }

    public static bool IsOllamaProcess(string processName) =>
        processName.Contains("ollama", StringComparison.OrdinalIgnoreCase);

    private static (string Name, double BaseMHz) ReadCpuInfoFromRegistry()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string name = key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "Unknown CPU";
            object? mhzObj = key?.GetValue("~MHz");
            double mhz = mhzObj is int m ? m : 0;
            return (name, mhz);
        }
        catch
        {
            return ("Unknown CPU", 0);
        }
    }

    private static int? DetectPhysicalCoreCount()
    {
        try
        {
            if (PerformanceCounterCategory.Exists("Processor Information"))
            {
                var cat = new PerformanceCounterCategory("Processor Information");
                // Format is "0,0", "0,1"... on single-socket systems
                int count = cat.GetInstanceNames()
                    .Count(n => !n.Contains("_Total", StringComparison.OrdinalIgnoreCase));
                if (count > 0)
                {
                    // Logical count; assume SMT 2x if >= 4 and even, else return null to let caller fallback
                    return count >= 2 && count % 2 == 0 ? count / 2 : count;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _totalCpuCounter?.Dispose();
        _perfPercentCounter?.Dispose();
        _thermalCounter?.Dispose();
        foreach (var (_, counter) in _coreCounters)
        {
            counter.Dispose();
        }
        _coreCounters.Clear();
    }
}
