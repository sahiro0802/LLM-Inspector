using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Ollama;

public sealed class OllamaMonitorService : IOllamaMonitorService
{
    private readonly HttpClient _httpClient;
    private readonly OllamaDiscoveryService _discoveryService;
    private readonly OllamaLogParser _logParser;
    private readonly ConcurrentDictionary<string, CachedModelShowInfo> _showCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (int Tokens, DateTimeOffset TimestampUtc)> _latestContextUsage = new(StringComparer.OrdinalIgnoreCase);

    private string? _activeEndpoint;
    private string _activeSource = "Not discovered";
    private bool _disposed;

    public event EventHandler<OllamaSnapshot>? SnapshotUpdated;
    public OllamaSnapshot? LatestSnapshot { get; private set; }
    public string? CustomEndpointUrl { get; set; }

    public OllamaMonitorService(
        OllamaDiscoveryService? discoveryService = null,
        OllamaLogParser? logParser = null,
        HttpClient? httpClient = null)
    {
        _discoveryService = discoveryService ?? new OllamaDiscoveryService();
        _logParser = logParser ?? new OllamaLogParser();
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
    }

    public void RecordObservedContextUsage(string modelName, int totalTokens, DateTimeOffset timestampUtc)
    {
        if (!string.IsNullOrWhiteSpace(modelName) && totalTokens > 0)
        {
            _latestContextUsage[modelName] = (totalTokens, timestampUtc);
        }
    }

    public async Task<OllamaSnapshot> PollOnceAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // 1. Discover or verify active endpoint
        (string? endpoint, string source, string? version, string? err) = await ResolveEndpointAsync(cancellationToken);
        if (endpoint is null)
        {
            var disconnected = new OllamaSnapshot(
                now,
                OllamaConnectionState.Disconnected,
                null,
                source,
                MetricValue<string>.Unavailable("Ollama /api/version", "", "Ollama", err ?? "Ollama not reachable", now),
                Array.Empty<LoadedModelPlacement>(),
                Array.Empty<InstalledModelInfo>(),
                err);

            LatestSnapshot = disconnected;
            SnapshotUpdated?.Invoke(this, disconnected);
            return disconnected;
        }

        _activeEndpoint = endpoint;
        _activeSource = source;

        try
        {
            Task<PsResponse?> psTask = _httpClient.GetFromJsonAsync<PsResponse>($"{endpoint}/api/ps", cancellationToken);
            Task<TagsResponse?> tagsTask = _httpClient.GetFromJsonAsync<TagsResponse>($"{endpoint}/api/tags", cancellationToken);
            await Task.WhenAll(psTask, tagsTask);

            PsResponse? ps = await psTask;
            TagsResponse? tags = await tagsTask;

            var installed = (tags?.Models ?? [])
                .Select(m => new InstalledModelInfo(
                    m.Name ?? "unknown",
                    m.Size,
                    m.Details?.ParameterSize ?? "",
                    m.Details?.QuantizationLevel ?? "",
                    m.Details?.Family ?? "",
                    m.ModifiedAt))
                .ToList();

            var psModels = ps?.Models ?? [];
            ParsedModelLoadLog? latestLog = psModels.Count > 0 ? _logParser.ReadLatestLoadInfo() : null;
            bool isMultiModelAmbiguous = psModels.Count > 1;

            var loadedPlacements = new List<LoadedModelPlacement>(psModels.Count);
            foreach (PsModelItem item in psModels)
            {
                string modelName = item.Name ?? item.Model ?? "unknown";
                CachedModelShowInfo? showInfo = await GetOrFetchShowInfoAsync(endpoint, modelName, cancellationToken);
                loadedPlacements.Add(BuildPlacement(item, showInfo, latestLog, isMultiModelAmbiguous, now));
            }

            OllamaConnectionState connState = loadedPlacements.Count > 0
                ? OllamaConnectionState.ConnectedLoaded
                : OllamaConnectionState.ConnectedIdle;

            var snapshot = new OllamaSnapshot(
                now,
                connState,
                endpoint,
                source,
                version is not null
                    ? MetricValue<string>.Measured(version, "Ollama /api/version", "", "Ollama", now)
                    : MetricValue<string>.Unavailable("Ollama /api/version", "", "Ollama", "Version missing", now),
                loadedPlacements,
                installed,
                null);

            LatestSnapshot = snapshot;
            SnapshotUpdated?.Invoke(this, snapshot);
            return snapshot;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _activeEndpoint = null;
            var degraded = new OllamaSnapshot(
                now,
                OllamaConnectionState.Disconnected,
                endpoint,
                source,
                MetricValue<string>.Unavailable("Ollama /api/version", "", "Ollama", ex.Message, now),
                Array.Empty<LoadedModelPlacement>(),
                Array.Empty<InstalledModelInfo>(),
                ex.Message);

            LatestSnapshot = degraded;
            SnapshotUpdated?.Invoke(this, degraded);
            return degraded;
        }
    }

    private LoadedModelPlacement BuildPlacement(
        PsModelItem item,
        CachedModelShowInfo? showInfo,
        ParsedModelLoadLog? log,
        bool isMultiModelAmbiguous,
        DateTimeOffset now)
    {
        string modelName = item.Name ?? item.Model ?? "unknown";
        long sizeBytes = item.Size;
        long vramBytes = item.SizeVram;
        long cpuEstBytes = Math.Max(0, sizeBytes - vramBytes);
        double vramPct = sizeBytes > 0 ? Math.Clamp((double)vramBytes / sizeBytes * 100.0, 0.0, 100.0) : 0.0;

        var modelSizeMetric = MetricValue<long>.Measured(sizeBytes, "Ollama /api/ps (size)", "B", modelName, now);
        var gpuMemMetric = MetricValue<long>.Measured(vramBytes, "Ollama /api/ps (size_vram)", "B", modelName, now);
        var cpuEstMetric = MetricValue<long>.Derived(cpuEstBytes, "max(0, size - size_vram)", "B", modelName, now,
            "Derived from /api/ps size minus size_vram; actual host RAM resident pages may vary.");
        var vramPctMetric = MetricValue<double>.Derived(vramPct, "size_vram / size * 100", "%", modelName, now,
            "Memory placement ratio only; distinct from layer offload ratio and GPU compute load.");

        string paramStr = item.Details?.ParameterSize ?? showInfo?.ParameterSize ?? "";
        var paramMetric = !string.IsNullOrEmpty(paramStr)
            ? MetricValue<string>.Measured(paramStr, "Ollama /api/ps & /api/show", "", modelName, now)
            : MetricValue<string>.Unavailable("Ollama /api/ps", "", modelName, "Not reported", now);

        string archStr = showInfo?.Architecture ?? item.Details?.Family ?? "";
        var archMetric = !string.IsNullOrEmpty(archStr)
            ? MetricValue<string>.Measured(archStr, "Ollama /api/show (general.architecture)", "", modelName, now)
            : MetricValue<string>.Unavailable("Ollama /api/show", "", modelName, "Not reported", now);

        string quantStr = item.Details?.QuantizationLevel ?? showInfo?.QuantizationLevel ?? "";
        var quantMetric = !string.IsNullOrEmpty(quantStr)
            ? MetricValue<string>.Measured(quantStr, "Ollama /api/ps", "", modelName, now)
            : MetricValue<string>.Unavailable("Ollama /api/ps", "", modelName, "Not reported", now);

        // Total layers from /api/show block_count (+1 output layer convention in llama.cpp when log reports total)
        MetricValue<int> totalLayersMetric = showInfo?.BlockCount is int bc
            ? MetricValue<int>.Measured(bc, "Ollama /api/show (*.block_count)", "layers", modelName, now)
            : MetricValue<int>.Unavailable("Ollama /api/show", "layers", modelName, "block_count not found", now);

        MetricValue<int> gpuLayersMetric;
        MetricValue<double> layerOffloadMetric;
        MetricValue<long> kvCacheMetric;
        MetricValue<int> configuredCtxMetric;

        if (!isMultiModelAmbiguous && log is not null && log.SourceLine != "Stale server.log entry")
        {
            if (log.GpuOffloadedLayers is int off && log.TotalLayers is int logTot && logTot > 0)
            {
                gpuLayersMetric = MetricValue<int>.Estimated(off, "Ollama server.log (load_tensors)", "layers", modelName,
                    "Parsed from latest server.log load_tensors block.", now);

                // Prefer log total layers if available for consistent ratio
                totalLayersMetric = MetricValue<int>.Estimated(logTot, "Ollama server.log (load_tensors)", "layers", modelName,
                    "Includes output/head layer reported by llama.cpp.", now);

                double ratio = Math.Clamp((double)off / logTot * 100.0, 0.0, 100.0);
                layerOffloadMetric = MetricValue<double>.Derived(ratio, "offloaded_layers / total_layers * 100", "%", modelName, now,
                    "Derived from server.log layer counts; distinct from VRAM byte placement ratio.");
            }
            else
            {
                gpuLayersMetric = MetricValue<int>.Unavailable("Ollama server.log", "layers", modelName, "Layer offload line not found in recent log", now);
                layerOffloadMetric = MetricValue<double>.Unavailable("Ollama server.log", "%", modelName, "Layer count unavailable", now);
            }

            kvCacheMetric = log.KvCacheBytes is long kv
                ? MetricValue<long>.Estimated(kv, "Ollama server.log (llama_kv_cache)", "B", modelName,
                    "Sum of KV buffer sizes parsed from latest server.log.", now)
                : MetricValue<long>.Unavailable("Ollama server.log", "B", modelName, "KV cache line not found", now);

            if (item.ContextLength > 0)
            {
                configuredCtxMetric = MetricValue<int>.Measured(item.ContextLength, "Ollama /api/ps (context_length)", "tokens", modelName, now);
            }
            else if (log.ContextSlotSize is int slot)
            {
                configuredCtxMetric = MetricValue<int>.Estimated(slot, "Ollama server.log (n_ctx_slot)", "tokens", modelName,
                    "Parsed from server.log n_ctx_slot.", now);
            }
            else if (showInfo?.ContextLength is int maxCtx)
            {
                configuredCtxMetric = MetricValue<int>.Estimated(maxCtx, "Ollama /api/show (model max context)", "tokens", modelName,
                    "Model maximum context length (active slot size may be smaller).", now);
            }
            else
            {
                configuredCtxMetric = MetricValue<int>.Unavailable("Ollama", "tokens", modelName, "Context length unavailable", now);
            }
        }
        else
        {
            string reason = isMultiModelAmbiguous
                ? "Multiple models loaded simultaneously; server.log cannot unambiguously attribute per-model layers/KV"
                : "Recent server.log entry unavailable or stale";

            gpuLayersMetric = MetricValue<int>.Unavailable("Ollama server.log", "layers", modelName, reason, now);
            layerOffloadMetric = MetricValue<double>.Unavailable("Ollama server.log", "%", modelName, reason, now);
            kvCacheMetric = MetricValue<long>.Unavailable("Ollama server.log", "B", modelName, reason, now);

            if (item.ContextLength > 0)
            {
                configuredCtxMetric = MetricValue<int>.Measured(item.ContextLength, "Ollama /api/ps (context_length)", "tokens", modelName, now);
            }
            else if (showInfo?.ContextLength is int maxCtx)
            {
                configuredCtxMetric = MetricValue<int>.Estimated(maxCtx, "Ollama /api/show (model max context)", "tokens", modelName,
                    "Model maximum context length.", now);
            }
            else
            {
                configuredCtxMetric = MetricValue<int>.Unavailable("Ollama", "tokens", modelName, reason, now);
            }
        }

        MetricValue<int> actualCtxMetric = _latestContextUsage.TryGetValue(modelName, out var ctxObs) &&
                                           (now - ctxObs.TimestampUtc).TotalMinutes < 30
            ? MetricValue<int>.Measured(ctxObs.Tokens, "Detailed Proxy (input + output tokens)", "tokens", modelName, ctxObs.TimestampUtc)
            : MetricValue<int>.Unavailable("Ollama API", "tokens", modelName, "Requires Detailed Proxy inference observation", now);

        string summary = vramPct >= 99.5
            ? "GPU Only (100% VRAM)"
            : vramPct <= 0.5
                ? "CPU Only (0% VRAM)"
                : $"Hybrid CPU+GPU ({vramPct:F1}% VRAM)";

        return new LoadedModelPlacement(
            modelName,
            item.Digest ?? "",
            ModelLoadState.Loaded,
            paramMetric,
            archMetric,
            quantMetric,
            modelSizeMetric,
            gpuMemMetric,
            cpuEstMetric,
            vramPctMetric,
            gpuLayersMetric,
            totalLayersMetric,
            layerOffloadMetric,
            configuredCtxMetric,
            actualCtxMetric,
            kvCacheMetric,
            item.ExpiresAt,
            summary);
    }

    private async Task<CachedModelShowInfo?> GetOrFetchShowInfoAsync(string endpoint, string modelName, CancellationToken ct)
    {
        if (_showCache.TryGetValue(modelName, out CachedModelShowInfo? cached))
        {
            return cached;
        }

        try
        {
            using HttpResponseMessage resp = await _httpClient.PostAsJsonAsync(
                $"{endpoint}/api/show",
                new { name = modelName },
                ct);

            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            JsonElement root = doc.RootElement;

            string? paramSize = null;
            string? quant = null;
            if (root.TryGetProperty("details", out JsonElement details))
            {
                if (details.TryGetProperty("parameter_size", out JsonElement psEl))
                {
                    paramSize = psEl.GetString();
                }
                if (details.TryGetProperty("quantization_level", out JsonElement qEl))
                {
                    quant = qEl.GetString();
                }
            }

            string? arch = null;
            int? blockCount = null;
            int? contextLength = null;

            if (root.TryGetProperty("model_info", out JsonElement modelInfo) && modelInfo.ValueKind == JsonValueKind.Object)
            {
                if (modelInfo.TryGetProperty("general.architecture", out JsonElement archEl))
                {
                    arch = archEl.GetString();
                }

                foreach (JsonProperty prop in modelInfo.EnumerateObject())
                {
                    if (prop.Name.EndsWith(".block_count", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetInt32(out int bc))
                    {
                        blockCount = bc;
                    }
                    else if (prop.Name.EndsWith(".context_length", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetInt32(out int ctx))
                    {
                        contextLength = ctx;
                    }
                }
            }

            var parsed = new CachedModelShowInfo(paramSize, quant, arch, blockCount, contextLength);
            _showCache[modelName] = parsed;
            return parsed;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(string? Endpoint, string Source, string? Version, string? Error)> ResolveEndpointAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(CustomEndpointUrl))
        {
            string? normalized = OllamaDiscoveryService.NormalizeBaseUrl(CustomEndpointUrl);
            if (normalized is not null)
            {
                (bool ok, string? ver, string? err) = await TryGetVersionAsync(normalized, ct);
                if (ok)
                {
                    return (normalized, "Settings (Custom Endpoint)", ver, null);
                }
                return (null, "Settings (Custom Endpoint)", null, err);
            }
        }

        if (_activeEndpoint is not null)
        {
            (bool ok, string? ver, _) = await TryGetVersionAsync(_activeEndpoint, ct);
            if (ok)
            {
                return (_activeEndpoint, _activeSource, ver, null);
            }
            _activeEndpoint = null;
        }

        string? lastErr = null;
        foreach (DiscoveredEndpoint candidate in _discoveryService.GetCandidateEndpoints(CustomEndpointUrl))
        {
            (bool ok, string? ver, string? err) = await TryGetVersionAsync(candidate.BaseUrl, ct);
            if (ok)
            {
                return (candidate.BaseUrl, candidate.Source, ver, null);
            }
            lastErr = err;
        }

        return (null, "Auto-discovery", null, lastErr ?? "No reachable Ollama endpoint found");
    }

    private async Task<(bool Ok, string? Version, string? Error)> TryGetVersionAsync(string baseUrl, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await _httpClient.GetAsync($"{baseUrl}/api/version", ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, $"HTTP {(int)resp.StatusCode}");
            }

            VersionResponse? v = await resp.Content.ReadFromJsonAsync<VersionResponse>(cancellationToken: ct);
            return (true, v?.Version, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _httpClient.Dispose();
    }

    private sealed record CachedModelShowInfo(
        string? ParameterSize,
        string? QuantizationLevel,
        string? Architecture,
        int? BlockCount,
        int? ContextLength);

    private sealed class VersionResponse
    {
        [JsonPropertyName("version")]
        public string? Version { get; set; }
    }

    private sealed class PsResponse
    {
        [JsonPropertyName("models")]
        public List<PsModelItem>? Models { get; set; }
    }

    private sealed class PsModelItem
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("model")]
        public string? Model { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("size_vram")]
        public long SizeVram { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        [JsonPropertyName("expires_at")]
        public DateTimeOffset? ExpiresAt { get; set; }

        [JsonPropertyName("context_length")]
        public int ContextLength { get; set; }

        [JsonPropertyName("details")]
        public ModelDetails? Details { get; set; }
    }

    private sealed class TagsResponse
    {
        [JsonPropertyName("models")]
        public List<TagModelItem>? Models { get; set; }
    }

    private sealed class TagModelItem
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("modified_at")]
        public DateTimeOffset ModifiedAt { get; set; }

        [JsonPropertyName("details")]
        public ModelDetails? Details { get; set; }
    }

    private sealed class ModelDetails
    {
        [JsonPropertyName("parameter_size")]
        public string? ParameterSize { get; set; }

        [JsonPropertyName("quantization_level")]
        public string? QuantizationLevel { get; set; }

        [JsonPropertyName("family")]
        public string? Family { get; set; }
    }
}
