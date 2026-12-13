using LlmInspector.Core.Models;

namespace LlmInspector.Core.Interfaces;

public interface ICpuMonitor : IDisposable
{
    Task<CpuSnapshot> SampleAsync(CancellationToken cancellationToken = default);
}

public interface IGpuMonitor : IDisposable
{
    string VendorName { get; }
    bool IsAvailable { get; }
    Task<IReadOnlyList<GpuSnapshot>> SampleAsync(CancellationToken cancellationToken = default);
}

public interface IMemoryMonitor : IDisposable
{
    Task<MemorySnapshot> SampleAsync(CancellationToken cancellationToken = default);
}

public interface IGpuProcessSupplementalProvider : IDisposable
{
    Task<IReadOnlyDictionary<int, (long DedicatedBytes, long SharedBytes, double EngineUtilPercent)>> SampleProcessGpuUsageAsync(
        CancellationToken cancellationToken = default);
}

public interface IHardwareMonitorCoordinator : IDisposable
{
    event EventHandler<HardwareSnapshot>? SnapshotUpdated;
    HardwareSnapshot? LatestSnapshot { get; }
    TimeSpan SamplingInterval { get; set; }
    bool IsRunning { get; }
    void Start();
    void Stop();
    Task<HardwareSnapshot> SampleOnceAsync(CancellationToken cancellationToken = default);
}

public interface IOllamaMonitorService : IDisposable
{
    event EventHandler<OllamaSnapshot>? SnapshotUpdated;
    OllamaSnapshot? LatestSnapshot { get; }
    string? CustomEndpointUrl { get; set; }
    Task<OllamaSnapshot> PollOnceAsync(CancellationToken cancellationToken = default);
}

public interface IInferenceProxyService : IAsyncDisposable
{
    event EventHandler<InferenceTelemetrySnapshot>? ActiveInferenceUpdated;
    event EventHandler<InferenceHistoryEntry>? InferenceCompleted;
    bool IsRunning { get; }
    string ListenUrl { get; }
    string UpstreamUrl { get; }
    IReadOnlyList<InferenceTelemetrySnapshot> ActiveRequests { get; }
    IReadOnlyList<InferenceHistoryEntry> History { get; }
    Task StartAsync(string listenUrl, string upstreamUrl, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    void ClearHistory();
}
