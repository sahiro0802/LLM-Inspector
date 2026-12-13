using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using LlmInspector.Core.Interfaces;

namespace LlmInspector.Platform.Windows;

/// <summary>
/// Supplements NVML per-process VRAM on Windows WDDM where NVML returns NVML_VALUE_NOT_AVAILABLE.
/// Uses Windows "GPU Process Memory" and "GPU Engine" performance counters.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsWddmGpuProcessProvider : IGpuProcessSupplementalProvider
{
    private readonly Dictionary<string, PerformanceCounter> _dedicatedCounters = new();
    private readonly Dictionary<string, PerformanceCounter> _sharedCounters = new();
    private readonly Dictionary<string, PerformanceCounter> _engineCounters = new();
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSample = DateTimeOffset.MinValue;
    private IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)> _cachedMap =
        new Dictionary<int, (long, long, double)>();
    private bool _disposed;

    public Task<IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)>> SampleProcessGpuUsageAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if ((now - _lastSample).TotalSeconds < 3.0 && _cachedMap.Count > 0)
        {
            return Task.FromResult(_cachedMap);
        }

        _lastSample = now;
        if ((now - _lastRefresh).TotalSeconds >= 6.0)
        {
            RefreshInstances();
            _lastRefresh = now;
        }

        var map = new Dictionary<int, (long Dedicated, long Shared, double Engine)>();

        foreach (var (instance, counter) in _dedicatedCounters.ToList())
        {
            if (!TryExtractPid(instance, out int pid))
            {
                continue;
            }

            try
            {
                long val = (long)counter.NextValue();
                var cur = map.GetValueOrDefault(pid);
                map[pid] = (cur.Dedicated + val, cur.Shared, cur.Engine);
            }
            catch
            {
                RemoveCounter(_dedicatedCounters, instance);
            }
        }

        foreach (var (instance, counter) in _sharedCounters.ToList())
        {
            if (!TryExtractPid(instance, out int pid))
            {
                continue;
            }

            try
            {
                long val = (long)counter.NextValue();
                var cur = map.GetValueOrDefault(pid);
                map[pid] = (cur.Dedicated, cur.Shared + val, cur.Engine);
            }
            catch
            {
                RemoveCounter(_sharedCounters, instance);
            }
        }

        foreach (var (instance, counter) in _engineCounters.ToList())
        {
            if (!TryExtractPid(instance, out int pid))
            {
                continue;
            }

            try
            {
                double val = counter.NextValue();
                var cur = map.GetValueOrDefault(pid);
                map[pid] = (cur.Dedicated, cur.Shared, Math.Max(cur.Engine, val));
            }
            catch
            {
                RemoveCounter(_engineCounters, instance);
            }
        }

        IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)> result = map;
        _cachedMap = result;
        return Task.FromResult(result);
    }

    private void RefreshInstances()
    {
        try
        {
            if (PerformanceCounterCategory.Exists("GPU Process Memory"))
            {
                var cat = new PerformanceCounterCategory("GPU Process Memory");
                string[] instances = cat.GetInstanceNames();
                SyncCounters(_dedicatedCounters, "GPU Process Memory", "Dedicated Usage", instances);
                SyncCounters(_sharedCounters, "GPU Process Memory", "Shared Usage", instances);
            }
        }
        catch
        {
            // Ignore when WDDM counter category is unavailable
        }

        try
        {
            if (PerformanceCounterCategory.Exists("GPU Engine"))
            {
                var cat = new PerformanceCounterCategory("GPU Engine");
                string[] instances = cat.GetInstanceNames()
                    .Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)
                             || n.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)
                             || n.Contains("engtype_Cuda", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                SyncCounters(_engineCounters, "GPU Engine", "Utilization Percentage", instances);
            }
        }
        catch
        {
            // Ignore
        }
    }

    private static void SyncCounters(
        Dictionary<string, PerformanceCounter> dict,
        string category,
        string counterName,
        string[] currentInstances)
    {
        var currentSet = new HashSet<string>(currentInstances, StringComparer.Ordinal);
        foreach (string stale in dict.Keys.Where(k => !currentSet.Contains(k)).ToList())
        {
            RemoveCounter(dict, stale);
        }

        foreach (string inst in currentInstances)
        {
            if (!dict.ContainsKey(inst) && TryExtractPid(inst, out _))
            {
                try
                {
                    var c = new PerformanceCounter(category, counterName, inst, true);
                    _ = c.NextValue();
                    dict[inst] = c;
                }
                catch
                {
                    // Skip
                }
            }
        }
    }

    private static void RemoveCounter(Dictionary<string, PerformanceCounter> dict, string key)
    {
        if (dict.Remove(key, out var c))
        {
            c.Dispose();
        }
    }

    private static bool TryExtractPid(string instanceName, out int pid)
    {
        Match m = PidRegex().Match(instanceName);
        if (m.Success && int.TryParse(m.Groups[1].Value, out pid))
        {
            return true;
        }
        pid = 0;
        return false;
    }

    [GeneratedRegex(@"pid_(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PidRegex();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        foreach (var c in _dedicatedCounters.Values) c.Dispose();
        foreach (var c in _sharedCounters.Values) c.Dispose();
        foreach (var c in _engineCounters.Values) c.Dispose();
        _dedicatedCounters.Clear();
        _sharedCounters.Clear();
        _engineCounters.Clear();
    }
}
