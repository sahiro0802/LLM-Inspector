using System.Diagnostics;
using System.Text;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Gpu.Nvidia;

public sealed class NvidiaNvmlGpuMonitor : IGpuMonitor
{
    private readonly IGpuProcessSupplementalProvider? _supplementalProvider;
    private readonly bool _initialized;
    private bool _disposed;

    public string VendorName => "NVIDIA (NVML)";
    public bool IsAvailable => _initialized && !_disposed;

    public unsafe NvidiaNvmlGpuMonitor(IGpuProcessSupplementalProvider? supplementalProvider = null)
    {
        _supplementalProvider = supplementalProvider;
        if (NvmlNative.TryLoad())
        {
            int rc = NvmlNative.InitV2();
            _initialized = rc == NvmlNative.NVML_SUCCESS;
        }
    }

    public async Task<IReadOnlyList<GpuSnapshot>> SampleAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_initialized)
        {
            return Array.Empty<GpuSnapshot>();
        }

        IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)>? supplemental = null;
        if (_supplementalProvider is not null)
        {
            try
            {
                supplemental = await _supplementalProvider.SampleProcessGpuUsageAsync(cancellationToken);
            }
            catch
            {
                supplemental = null;
            }
        }

        return SampleDevicesSync(supplemental);
    }

    private unsafe IReadOnlyList<GpuSnapshot> SampleDevicesSync(
        IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)>? supplemental)
    {

        uint count = 0;
        if (NvmlNative.DeviceGetCountV2(&count) != NvmlNative.NVML_SUCCESS || count == 0)
        {
            return Array.Empty<GpuSnapshot>();
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var list = new List<GpuSnapshot>((int)count);

        for (uint i = 0; i < count; i++)
        {
            IntPtr device = IntPtr.Zero;
            if (NvmlNative.DeviceGetHandleByIndexV2(i, &device) != NvmlNative.NVML_SUCCESS || device == IntPtr.Zero)
            {
                continue;
            }

            string name = ReadDeviceString(device, NvmlNative.DeviceGetName) ?? $"NVIDIA GPU {i}";
            string uuid = ReadDeviceString(device, NvmlNative.DeviceGetUUID) ?? $"gpu-{i}";

            MetricValue<double> gpuUtil = MetricValue<double>.Unavailable("NVIDIA NVML", "%", name, "Query failed", now);
            MetricValue<double> memCtrlUtil = MetricValue<double>.Unavailable("NVIDIA NVML", "%", name, "Query failed", now);
            if (NvmlNative.DeviceGetUtilizationRates != null)
            {
                NvmlNative.NvmlUtilization util;
                if (NvmlNative.DeviceGetUtilizationRates(device, &util) == NvmlNative.NVML_SUCCESS)
                {
                    gpuUtil = MetricValue<double>.Measured(util.Gpu, "NVIDIA NVML (UtilizationRates.gpu)", "%", name, now);
                    memCtrlUtil = MetricValue<double>.Measured(util.Memory, "NVIDIA NVML (UtilizationRates.memory)", "%", name, now);
                }
            }

            MetricValue<long> vramUsed = MetricValue<long>.Unavailable("NVIDIA NVML", "B", name, "Query failed", now);
            MetricValue<long> vramTotal = MetricValue<long>.Unavailable("NVIDIA NVML", "B", name, "Query failed", now);
            if (NvmlNative.DeviceGetMemoryInfo != null)
            {
                NvmlNative.NvmlMemory mem;
                if (NvmlNative.DeviceGetMemoryInfo(device, &mem) == NvmlNative.NVML_SUCCESS)
                {
                    vramUsed = MetricValue<long>.Measured((long)mem.Used, "NVIDIA NVML (MemoryInfo.used)", "B", name, now);
                    vramTotal = MetricValue<long>.Measured((long)mem.Total, "NVIDIA NVML (MemoryInfo.total)", "B", name, now);
                }
            }

            MetricValue<double> temp = QueryUInt(device, name, now, "°C", "NVIDIA NVML (Temperature)",
                (d, ptr) => NvmlNative.DeviceGetTemperature != null ? NvmlNative.DeviceGetTemperature(d, NvmlNative.NVML_TEMPERATURE_GPU, (uint*)ptr) : -1,
                v => v);

            MetricValue<double> powerDraw = QueryUInt(device, name, now, "W", "NVIDIA NVML (PowerUsage)",
                (d, ptr) => NvmlNative.DeviceGetPowerUsage != null ? NvmlNative.DeviceGetPowerUsage(d, (uint*)ptr) : -1,
                v => v / 1000.0);

            MetricValue<double> powerLimit = QueryUInt(device, name, now, "W", "NVIDIA NVML (EnforcedPowerLimit)",
                (d, ptr) => NvmlNative.DeviceGetEnforcedPowerLimit != null ? NvmlNative.DeviceGetEnforcedPowerLimit(d, (uint*)ptr) : -1,
                v => v / 1000.0);

            MetricValue<double> gpuClock = QueryUInt(device, name, now, "MHz", "NVIDIA NVML (Clock Graphics)",
                (d, ptr) => NvmlNative.DeviceGetClockInfo != null ? NvmlNative.DeviceGetClockInfo(d, NvmlNative.NVML_CLOCK_GRAPHICS, (uint*)ptr) : -1,
                v => v);

            MetricValue<double> memClock = QueryUInt(device, name, now, "MHz", "NVIDIA NVML (Clock Memory)",
                (d, ptr) => NvmlNative.DeviceGetClockInfo != null ? NvmlNative.DeviceGetClockInfo(d, NvmlNative.NVML_CLOCK_MEM, (uint*)ptr) : -1,
                v => v);

            MetricValue<double> pcieTx = QueryUInt(device, name, now, "KB/s", "NVIDIA NVML (PCIe TX)",
                (d, ptr) => NvmlNative.DeviceGetPcieThroughput != null ? NvmlNative.DeviceGetPcieThroughput(d, NvmlNative.NVML_PCIE_UTIL_TX_BYTES, (uint*)ptr) : -1,
                v => v);

            MetricValue<double> pcieRx = QueryUInt(device, name, now, "KB/s", "NVIDIA NVML (PCIe RX)",
                (d, ptr) => NvmlNative.DeviceGetPcieThroughput != null ? NvmlNative.DeviceGetPcieThroughput(d, NvmlNative.NVML_PCIE_UTIL_RX_BYTES, (uint*)ptr) : -1,
                v => v);

            MetricValue<int> pcieGen = QueryUIntInt(device, name, now, "", "NVIDIA NVML (PCIe Link Gen)",
                (d, ptr) => NvmlNative.DeviceGetCurrPcieLinkGeneration != null ? NvmlNative.DeviceGetCurrPcieLinkGeneration(d, (uint*)ptr) : -1);

            MetricValue<int> pcieWidth = QueryUIntInt(device, name, now, "", "NVIDIA NVML (PCIe Link Width)",
                (d, ptr) => NvmlNative.DeviceGetCurrPcieLinkWidth != null ? NvmlNative.DeviceGetCurrPcieLinkWidth(d, (uint*)ptr) : -1);

            MetricValue<double> fanSpeed = QueryUInt(device, name, now, "%", "NVIDIA NVML (FanSpeed)",
                (d, ptr) => NvmlNative.DeviceGetFanSpeed != null ? NvmlNative.DeviceGetFanSpeed(d, (uint*)ptr) : -1,
                v => v);

            IReadOnlyList<GpuProcessUsage> processes = SampleGpuProcesses(device, name, now, supplemental);

            list.Add(new GpuSnapshot(
                (int)i,
                uuid,
                MetricValue<string>.Measured(name, "NVIDIA NVML", "", name, now),
                "NVIDIA",
                gpuUtil,
                vramUsed,
                vramTotal,
                memCtrlUtil,
                temp,
                powerDraw,
                powerLimit,
                gpuClock,
                memClock,
                pcieTx,
                pcieRx,
                pcieGen,
                pcieWidth,
                fanSpeed,
                processes));
        }

        return list;
    }

    private static unsafe IReadOnlyList<GpuProcessUsage> SampleGpuProcesses(
        IntPtr device,
        string gpuName,
        DateTimeOffset now,
        IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)>? supplemental)
    {
        var merged = new Dictionary<int, (ulong NvmlVram, bool HasNvml)>();

        CollectNvmlProcesses(device, NvmlNative.DeviceGetComputeRunningProcessesV3, merged);
        CollectNvmlProcesses(device, NvmlNative.DeviceGetGraphicsRunningProcessesV3, merged);

        if (supplemental is not null)
        {
            foreach (var kv in supplemental)
            {
                if (!merged.ContainsKey(kv.Key) && (kv.Value.DedicatedBytes > 0 || kv.Value.EngineUtilPercent > 0))
                {
                    merged[kv.Key] = (NvmlNative.NVML_VALUE_NOT_AVAILABLE, false);
                }
            }
        }

        var result = new List<GpuProcessUsage>();
        foreach (var (pid, info) in merged)
        {
            string procName = ResolveProcessName(pid);
            bool isOllama = procName.Contains("ollama", StringComparison.OrdinalIgnoreCase);

            MetricValue<long> vramMetric;
            MetricValue<double> engineMetric = MetricValue<double>.Unavailable("NVIDIA NVML", "%", procName, "Per-process engine utilization not provided by NVML", now);

            if (info.HasNvml && info.NvmlVram != NvmlNative.NVML_VALUE_NOT_AVAILABLE)
            {
                vramMetric = MetricValue<long>.Measured((long)info.NvmlVram, "NVIDIA NVML", "B", $"{procName} ({pid})", now);
            }
            else if (supplemental is not null && supplemental.TryGetValue(pid, out var wddm) && wddm.DedicatedBytes > 0)
            {
                vramMetric = MetricValue<long>.Measured(
                    wddm.DedicatedBytes,
                    "Windows GPU Process Memory (WDDM)",
                    "B",
                    $"{procName} ({pid})",
                    now,
                    "NVML returned N/A under WDDM; supplemented via Windows GPU Process Memory counter.");
            }
            else
            {
                vramMetric = MetricValue<long>.Unavailable(
                    "NVIDIA NVML / WDDM",
                    "B",
                    $"{procName} ({pid})",
                    "WDDM driver restricts per-process NVML VRAM reporting",
                    now);
            }

            if (supplemental is not null && supplemental.TryGetValue(pid, out var wddmEng))
            {
                engineMetric = MetricValue<double>.Measured(wddmEng.EngineUtilPercent, "Windows GPU Engine Counter", "%", $"{procName} ({pid})", now);
            }

            result.Add(new GpuProcessUsage(pid, procName, vramMetric, engineMetric, isOllama));
        }

        return result
            .OrderByDescending(p => p.IsOllamaRelated)
            .ThenByDescending(p => p.VramBytes.IsAvailable ? p.VramBytes.Value : 0)
            .ThenByDescending(p => p.GpuEngineUtilizationPercent.IsAvailable ? p.GpuEngineUtilizationPercent.Value : 0)
            .Take(20)
            .ToList();
    }

    private static unsafe void CollectNvmlProcesses(
        IntPtr device,
        delegate* unmanaged[Cdecl]<IntPtr, uint*, NvmlNative.NvmlProcessInfo*, int> fn,
        Dictionary<int, (ulong NvmlVram, bool HasNvml)> merged)
    {
        if (fn == null)
        {
            return;
        }

        uint count = 0;
        int rc = fn(device, &count, null);
        if (rc != NvmlNative.NVML_ERROR_INSUFFICIENT_SIZE || count == 0)
        {
            return;
        }

        var buffer = new NvmlNative.NvmlProcessInfo[count + 8];
        uint capacity = (uint)buffer.Length;
        fixed (NvmlNative.NvmlProcessInfo* ptr = buffer)
        {
            if (fn(device, &capacity, ptr) != NvmlNative.NVML_SUCCESS)
            {
                return;
            }
        }

        for (int i = 0; i < capacity; i++)
        {
            int pid = (int)buffer[i].Pid;
            ulong mem = buffer[i].UsedGpuMemory;
            if (!merged.TryGetValue(pid, out var existing) || (existing.NvmlVram == NvmlNative.NVML_VALUE_NOT_AVAILABLE && mem != NvmlNative.NVML_VALUE_NOT_AVAILABLE))
            {
                merged[pid] = (mem, true);
            }
        }
    }

    private static string ResolveProcessName(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return $"PID {pid}";
        }
    }

    private static unsafe string? ReadDeviceString(IntPtr device, delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int> fn)
    {
        if (fn == null)
        {
            return null;
        }

        byte* buf = stackalloc byte[128];
        if (fn(device, buf, 128) != NvmlNative.NVML_SUCCESS)
        {
            return null;
        }

        int len = 0;
        while (len < 128 && buf[len] != 0)
        {
            len++;
        }

        return Encoding.ASCII.GetString(buf, len);
    }

    private static unsafe MetricValue<double> QueryUInt(
        IntPtr device,
        string target,
        DateTimeOffset now,
        string unit,
        string source,
        Func<IntPtr, nint, int> call,
        Func<uint, double> convert)
    {
        uint val = 0;
        int rc = call(device, (nint)(&val));
        return rc == NvmlNative.NVML_SUCCESS
            ? MetricValue<double>.Measured(convert(val), source, unit, target, now)
            : MetricValue<double>.Unavailable(source, unit, target, $"NVML status {rc}", now);
    }

    private static unsafe MetricValue<int> QueryUIntInt(
        IntPtr device,
        string target,
        DateTimeOffset now,
        string unit,
        string source,
        Func<IntPtr, nint, int> call)
    {
        uint val = 0;
        int rc = call(device, (nint)(&val));
        return rc == NvmlNative.NVML_SUCCESS
            ? MetricValue<int>.Measured((int)val, source, unit, target, now)
            : MetricValue<int>.Unavailable(source, unit, target, $"NVML status {rc}", now);
    }

    public unsafe void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_initialized && NvmlNative.Shutdown != null)
        {
            try
            {
                _ = NvmlNative.Shutdown();
            }
            catch
            {
            }
        }
    }
}
