using LlmInspector.Core.Metrics;

namespace LlmInspector.Core.Models;

public enum OllamaConnectionState
{
    Disconnected,
    ConnectedIdle,
    ConnectedLoaded,
    Degraded
}

public enum ModelLoadState
{
    Unloaded,
    Loading,
    Loaded,
    Unknown
}

public enum InferenceExecutionState
{
    Idle,
    LoadingModel,
    ProcessingPrompt,
    Generating,
    Completed,
    Cancelled,
    Failed
}

public sealed record LoadedModelPlacement(
    string ModelName,
    string ModelDigest,
    ModelLoadState LoadState,
    MetricValue<string> ParameterCount,
    MetricValue<string> Architecture,
    MetricValue<string> Quantization,
    MetricValue<long> ModelSizeBytes,
    MetricValue<long> GpuMemoryBytes,
    MetricValue<long> CpuEstimatedMemoryBytes,
    MetricValue<double> VramPlacementPercent,
    MetricValue<int> GpuOffloadedLayers,
    MetricValue<int> TotalLayers,
    MetricValue<double> LayerOffloadPercent,
    MetricValue<int> ConfiguredContextLength,
    MetricValue<int> ActualContextUsageTokens,
    MetricValue<long> KvCacheBytes,
    DateTimeOffset? ExpiresAtUtc,
    string PlacementSummary);

public sealed record InstalledModelInfo(
    string Name,
    long SizeBytes,
    string ParameterSize,
    string QuantizationLevel,
    string Family,
    DateTimeOffset ModifiedAt);

public sealed record OllamaSnapshot(
    DateTimeOffset TimestampUtc,
    OllamaConnectionState ConnectionState,
    string? EndpointUrl,
    string DiscoverySource,
    MetricValue<string> Version,
    IReadOnlyList<LoadedModelPlacement> LoadedModels,
    IReadOnlyList<InstalledModelInfo> InstalledModels,
    string? LastError);

public sealed record InferenceTelemetrySnapshot(
    string RequestId,
    string ModelName,
    string EndpointPath,
    InferenceExecutionState State,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    MetricValue<double> CurrentTokensPerSec,
    MetricValue<double> AverageTokensPerSec,
    MetricValue<double> MaxTokensPerSec,
    MetricValue<double> PromptEvalTokensPerSec,
    MetricValue<int> InputTokens,
    MetricValue<int> OutputTokens,
    MetricValue<double> TtftMs,
    MetricValue<double> TimeToFirstVisibleAnswerMs,
    MetricValue<double> ModelLoadDurationMs,
    MetricValue<double> TotalDurationMs,
    bool IsDetailedProxyMode,
    string? ErrorMessage);

public sealed record InferenceHistoryEntry(
    string RequestId,
    string ModelName,
    string EndpointPath,
    InferenceExecutionState FinalState,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    MetricValue<int> InputTokens,
    MetricValue<int> OutputTokens,
    MetricValue<double> AverageTokensPerSec,
    MetricValue<double> MaxTokensPerSec,
    MetricValue<double> PromptEvalTokensPerSec,
    MetricValue<double> TtftMs,
    MetricValue<double> TimeToFirstVisibleAnswerMs,
    MetricValue<double> ModelLoadDurationMs,
    MetricValue<double> TotalDurationMs,
    string? ErrorMessage);
