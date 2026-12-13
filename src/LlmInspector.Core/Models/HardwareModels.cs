using LlmInspector.Core.Metrics;

namespace LlmInspector.Core.Models;

public sealed record CpuProcessUsage(
    int Pid,
    string Name,
    MetricValue<double> CpuPercent,
    MetricValue<long> WorkingSetBytes,
    bool IsOllamaRelated);

public sealed record CpuSnapshot(
    DateTimeOffset TimestampUtc,
    MetricValue<string> Name,
    int PhysicalCores,
    int LogicalProcessors,
    MetricValue<double> TotalUtilizationPercent,
    IReadOnlyList<MetricValue<double>> CoreUtilizationsPercent,
    MetricValue<double> ClockMHz,
    MetricValue<double> TemperatureCelsius,
    IReadOnlyList<CpuProcessUsage> TopProcesses);

public sealed record GpuProcessUsage(
    int Pid,
    string ProcessName,
    MetricValue<long> VramBytes,
    MetricValue<double> GpuEngineUtilizationPercent,
    bool IsOllamaRelated);

public sealed record GpuSnapshot(
    int Index,
    string DeviceId,
    MetricValue<string> Name,
    string Vendor,
    MetricValue<double> GpuUtilizationPercent,
    MetricValue<long> VramUsedBytes,
    MetricValue<long> VramTotalBytes,
    MetricValue<double> MemoryControllerUtilizationPercent,
    MetricValue<double> TemperatureCelsius,
    MetricValue<double> PowerDrawWatts,
    MetricValue<double> PowerLimitWatts,
    MetricValue<double> GraphicsClockMHz,
    MetricValue<double> MemoryClockMHz,
    MetricValue<double> PcieTxKBps,
    MetricValue<double> PcieRxKBps,
    MetricValue<int> PcieLinkGen,
    MetricValue<int> PcieLinkWidth,
    MetricValue<double> FanSpeedPercent,
    IReadOnlyList<GpuProcessUsage> Processes);

public sealed record MemorySnapshot(
    DateTimeOffset TimestampUtc,
    MetricValue<long> TotalBytes,
    MetricValue<long> UsedBytes,
    MetricValue<long> AvailableBytes,
    MetricValue<long> OllamaProcessesWorkingSetBytes,
    MetricValue<long> OllamaProcessesPrivateBytes);

public sealed record HardwareSnapshot(
    DateTimeOffset TimestampUtc,
    CpuSnapshot Cpu,
    IReadOnlyList<GpuSnapshot> Gpus,
    MemorySnapshot Memory,
    MetricValue<double> AppCpuPercent,
    MetricValue<long> AppWorkingSetBytes,
    MetricValue<long> AppPrivateBytes);
