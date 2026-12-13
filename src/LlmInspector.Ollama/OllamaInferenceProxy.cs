using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LlmInspector.Ollama;

public sealed class OllamaInferenceProxy : IInferenceProxyService
{
    private readonly ITokenEstimator _tokenEstimator;
    private readonly ConcurrentDictionary<string, InferenceTelemetrySnapshot> _activeRequests = new();
    private readonly RingBuffer<InferenceHistoryEntry> _history = new(500);
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private WebApplication? _app;
    private HttpClient? _upstreamClient;
    private bool _disposed;

    public event EventHandler<InferenceTelemetrySnapshot>? ActiveInferenceUpdated;
    public event EventHandler<InferenceHistoryEntry>? InferenceCompleted;
    public Action<string, int, DateTimeOffset>? OnContextUsageObserved { get; set; }

    public bool IsRunning { get; private set; }
    public string ListenUrl { get; private set; } = "http://127.0.0.1:11435";
    public string UpstreamUrl { get; private set; } = "http://127.0.0.1:11434";

    public IReadOnlyList<InferenceTelemetrySnapshot> ActiveRequests => _activeRequests.Values.OrderByDescending(r => r.StartedAtUtc).ToList();
    public IReadOnlyList<InferenceHistoryEntry> History => _history.ToArray().Reverse().ToList();

    public OllamaInferenceProxy(ITokenEstimator? tokenEstimator = null)
    {
        _tokenEstimator = tokenEstimator ?? new BpeTokenEstimator();
    }

    public async Task StartAsync(string listenUrl, string upstreamUrl, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (IsRunning)
            {
                await StopInternalAsync();
            }

            ListenUrl = listenUrl.TrimEnd('/');
            UpstreamUrl = upstreamUrl.TrimEnd('/');

            _upstreamClient = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls(ListenUrl);

            WebApplication app = builder.Build();
            app.Map("/{**catchAll}", HandleProxyRequestAsync);

            await app.StartAsync(cancellationToken);
            _app = app;
            IsRunning = true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            await StopInternalAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void ClearHistory() => _history.Clear();

    private async Task StopInternalAsync()
    {
        IsRunning = false;
        if (_app is not null)
        {
            try
            {
                await _app.StopAsync(CancellationToken.None);
                await _app.DisposeAsync();
            }
            catch
            {
            }
            _app = null;
        }

        _upstreamClient?.Dispose();
        _upstreamClient = null;
        _activeRequests.Clear();
    }

    private async Task HandleProxyRequestAsync(HttpContext context)
    {
        if (_upstreamClient is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        string path = context.Request.Path.Value ?? "/";
        string query = context.Request.QueryString.Value ?? "";
        string targetUri = $"{UpstreamUrl}{path}{query}";

        bool isInferenceEndpoint =
            path.Equals("/api/generate", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/chat", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/v1/chat/completions", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/v1/completions", StringComparison.OrdinalIgnoreCase);

        byte[]? requestBytes = null;
        string modelName = "unknown";

        if (context.Request.ContentLength is > 0 || HttpMethods.IsPost(context.Request.Method))
        {
            using var ms = new MemoryStream();
            await context.Request.Body.CopyToAsync(ms, context.RequestAborted);
            requestBytes = ms.ToArray();

            if (isInferenceEndpoint && requestBytes.Length > 0)
            {
                modelName = TryExtractModelName(requestBytes) ?? "unknown";
            }
        }

        using var upstreamReq = new HttpRequestMessage(new HttpMethod(context.Request.Method), targetUri);
        if (requestBytes is not null)
        {
            upstreamReq.Content = new ByteArrayContent(requestBytes);
            if (!string.IsNullOrEmpty(context.Request.ContentType))
            {
                upstreamReq.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);
            }
        }

        // Forward headers transparently without storing credentials or copying hop-by-hop headers
        foreach (var header in context.Request.Headers)
        {
            if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            upstreamReq.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }

        if (!isInferenceEndpoint)
        {
            await ForwardNonInferenceAsync(context, upstreamReq);
            return;
        }

        await ForwardAndMeasureInferenceAsync(context, upstreamReq, modelName, path);
    }

    private async Task ForwardNonInferenceAsync(HttpContext context, HttpRequestMessage upstreamReq)
    {
        try
        {
            using HttpResponseMessage resp = await _upstreamClient!.SendAsync(
                upstreamReq,
                HttpCompletionOption.ResponseHeadersRead,
                context.RequestAborted);

            context.Response.StatusCode = (int)resp.StatusCode;
            CopyResponseHeaders(resp, context.Response);
            await resp.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client cancelled
        }
        catch (Exception ex)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                await context.Response.WriteAsync($"Upstream Ollama error: {ex.Message}");
            }
        }
    }

    private async Task ForwardAndMeasureInferenceAsync(
        HttpContext context,
        HttpRequestMessage upstreamReq,
        string modelName,
        string endpointPath)
    {
        string requestId = Guid.NewGuid().ToString("N")[..8];
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();

        var tracker = new ActiveInferenceTracker(requestId, modelName, endpointPath, startedAt, _tokenEstimator);
        UpdateActive(tracker.ToSnapshot(InferenceExecutionState.ProcessingPrompt, sw.Elapsed.TotalMilliseconds));

        try
        {
            using HttpResponseMessage resp = await _upstreamClient!.SendAsync(
                upstreamReq,
                HttpCompletionOption.ResponseHeadersRead,
                context.RequestAborted);

            context.Response.StatusCode = (int)resp.StatusCode;
            CopyResponseHeaders(resp, context.Response);

            if (!resp.IsSuccessStatusCode)
            {
                string errBody = await resp.Content.ReadAsStringAsync(context.RequestAborted);
                await context.Response.WriteAsync(errBody, context.RequestAborted);
                FinalizeTracker(tracker, InferenceExecutionState.Failed, sw.Elapsed.TotalMilliseconds, $"HTTP {(int)resp.StatusCode}");
                return;
            }

            await using Stream upstreamStream = await resp.Content.ReadAsStreamAsync(context.RequestAborted);
            using var reader = new StreamReader(upstreamStream, Encoding.UTF8);

            DateTimeOffset lastEmit = DateTimeOffset.UtcNow;

            while (!context.RequestAborted.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(context.RequestAborted);
                if (line is null)
                {
                    break;
                }

                // Forward immediately without buffering
                byte[] lineBytes = Encoding.UTF8.GetBytes(line + "\n");
                await context.Response.Body.WriteAsync(lineBytes, context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                string jsonPayload = line.StartsWith("data:", StringComparison.Ordinal)
                    ? line["data:".Length..].Trim()
                    : line.Trim();

                if (jsonPayload == "[DONE]")
                {
                    continue;
                }

                tracker.ProcessStreamChunk(jsonPayload, sw.Elapsed.TotalMilliseconds);

                DateTimeOffset now = DateTimeOffset.UtcNow;
                if ((now - lastEmit).TotalMilliseconds >= 100 || tracker.IsCompletedByUpstream)
                {
                    lastEmit = now;
                    UpdateActive(tracker.ToSnapshot(
                        tracker.IsCompletedByUpstream ? InferenceExecutionState.Completed : InferenceExecutionState.Generating,
                        sw.Elapsed.TotalMilliseconds));
                }
            }

            InferenceExecutionState finalState = context.RequestAborted.IsCancellationRequested
                ? InferenceExecutionState.Cancelled
                : InferenceExecutionState.Completed;

            FinalizeTracker(tracker, finalState, sw.Elapsed.TotalMilliseconds, null);
        }
        catch (OperationCanceledException)
        {
            FinalizeTracker(tracker, InferenceExecutionState.Cancelled, sw.Elapsed.TotalMilliseconds, "Cancelled by client");
        }
        catch (Exception ex)
        {
            FinalizeTracker(tracker, InferenceExecutionState.Failed, sw.Elapsed.TotalMilliseconds, ex.Message);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                await context.Response.WriteAsync($"Proxy error: {ex.Message}");
            }
        }
    }

    private void UpdateActive(InferenceTelemetrySnapshot snapshot)
    {
        _activeRequests[snapshot.RequestId] = snapshot;
        ActiveInferenceUpdated?.Invoke(this, snapshot);
    }

    private void FinalizeTracker(ActiveInferenceTracker tracker, InferenceExecutionState finalState, double totalElapsedMs, string? error)
    {
        _activeRequests.TryRemove(tracker.RequestId, out _);
        InferenceTelemetrySnapshot finalSnap = tracker.ToSnapshot(finalState, totalElapsedMs, error);
        ActiveInferenceUpdated?.Invoke(this, finalSnap);

        var entry = new InferenceHistoryEntry(
            finalSnap.RequestId,
            finalSnap.ModelName,
            finalSnap.EndpointPath,
            finalState,
            finalSnap.StartedAtUtc,
            DateTimeOffset.UtcNow,
            finalSnap.InputTokens,
            finalSnap.OutputTokens,
            finalSnap.AverageTokensPerSec,
            finalSnap.MaxTokensPerSec,
            finalSnap.PromptEvalTokensPerSec,
            finalSnap.TtftMs,
            finalSnap.TimeToFirstVisibleAnswerMs,
            finalSnap.ModelLoadDurationMs,
            finalSnap.TotalDurationMs,
            error);

        _history.Add(entry);
        InferenceCompleted?.Invoke(this, entry);

        if (finalSnap.InputTokens.IsAvailable && finalSnap.OutputTokens.IsAvailable)
        {
            int totalCtx = finalSnap.InputTokens.Value + finalSnap.OutputTokens.Value;
            OnContextUsageObserved?.Invoke(finalSnap.ModelName, totalCtx, DateTimeOffset.UtcNow);
        }
    }

    private static void CopyResponseHeaders(HttpResponseMessage upstream, HttpResponse target)
    {
        foreach (var h in upstream.Headers)
        {
            if (!h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                target.Headers[h.Key] = h.Value.ToArray();
            }
        }

        foreach (var h in upstream.Content.Headers)
        {
            if (!h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                target.Headers[h.Key] = h.Value.ToArray();
            }
        }
    }

    private static string? TryExtractModelName(byte[] jsonBytes)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.TryGetProperty("model", out JsonElement modelEl))
            {
                return modelEl.GetString();
            }
        }
        catch
        {
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await StopAsync();
        _lifecycleLock.Dispose();
    }

    private sealed class ActiveInferenceTracker
    {
        private readonly ITokenEstimator _estimator;
        private readonly StringBuilder _accumulatedText = new();
        private readonly StringBuilder _accumulatedVisibleText = new();
        private readonly Queue<(double ElapsedMs, int TotalEstimatedTokens)> _window = new();

        private double? _ttftMs;
        private double? _firstVisibleMs;
        private int _estimatedOutputTokens;
        private double _currentTokPerSec;
        private double _maxTokPerSec;

        // Official Ollama completion metrics
        private int? _officialPromptTokens;
        private double? _officialPromptEvalMs;
        private int? _officialOutputTokens;
        private double? _officialEvalMs;
        private double? _officialLoadMs;
        private double? _officialTotalMs;

        public string RequestId { get; }
        public string ModelName { get; }
        public string EndpointPath { get; }
        public DateTimeOffset StartedAtUtc { get; }
        public bool IsCompletedByUpstream { get; private set; }

        public ActiveInferenceTracker(
            string requestId,
            string modelName,
            string endpointPath,
            DateTimeOffset startedAtUtc,
            ITokenEstimator estimator)
        {
            RequestId = requestId;
            ModelName = modelName;
            EndpointPath = endpointPath;
            StartedAtUtc = startedAtUtc;
            _estimator = estimator;
        }

        public void ProcessStreamChunk(string jsonPayload, double elapsedMs)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(jsonPayload);
                JsonElement root = doc.RootElement;

                string? visiblePiece = null;
                string? thinkingPiece = null;

                // /api/generate
                if (root.TryGetProperty("response", out JsonElement respEl) && respEl.ValueKind == JsonValueKind.String)
                {
                    visiblePiece = respEl.GetString();
                }

                // /api/chat
                if (root.TryGetProperty("message", out JsonElement msgEl) && msgEl.ValueKind == JsonValueKind.Object)
                {
                    if (msgEl.TryGetProperty("content", out JsonElement contentEl) && contentEl.ValueKind == JsonValueKind.String)
                    {
                        visiblePiece = contentEl.GetString();
                    }
                    if (msgEl.TryGetProperty("thinking", out JsonElement thinkEl) && thinkEl.ValueKind == JsonValueKind.String)
                    {
                        thinkingPiece = thinkEl.GetString();
                    }
                }

                // /api/generate thinking
                if (root.TryGetProperty("thinking", out JsonElement genThinkEl) && genThinkEl.ValueKind == JsonValueKind.String)
                {
                    thinkingPiece ??= genThinkEl.GetString();
                }

                // OpenAI /v1/chat/completions
                if (root.TryGetProperty("choices", out JsonElement choicesEl) && choicesEl.ValueKind == JsonValueKind.Array && choicesEl.GetArrayLength() > 0)
                {
                    JsonElement first = choicesEl[0];
                    if (first.TryGetProperty("delta", out JsonElement deltaEl) &&
                        deltaEl.TryGetProperty("content", out JsonElement dContent) &&
                        dContent.ValueKind == JsonValueKind.String)
                    {
                        visiblePiece = dContent.GetString();
                    }
                }

                bool hasAnyToken = !string.IsNullOrEmpty(visiblePiece) || !string.IsNullOrEmpty(thinkingPiece);
                if (hasAnyToken)
                {
                    _ttftMs ??= elapsedMs;
                    if (!string.IsNullOrEmpty(thinkingPiece))
                    {
                        _accumulatedText.Append(thinkingPiece);
                    }
                    if (!string.IsNullOrEmpty(visiblePiece))
                    {
                        _firstVisibleMs ??= elapsedMs;
                        _accumulatedText.Append(visiblePiece);
                        _accumulatedVisibleText.Append(visiblePiece);
                    }

                    // BPE estimate on accumulated generated text (never chunk count)
                    _estimatedOutputTokens = _estimator.EstimateTokenCount(_accumulatedText.ToString());
                    UpdateWindowSpeed(elapsedMs, _estimatedOutputTokens);
                }

                if (root.TryGetProperty("done", out JsonElement doneEl) && doneEl.ValueKind == JsonValueKind.True)
                {
                    IsCompletedByUpstream = true;
                    if (root.TryGetProperty("prompt_eval_count", out JsonElement pec) && pec.TryGetInt32(out int pCount))
                    {
                        _officialPromptTokens = pCount;
                    }
                    if (root.TryGetProperty("prompt_eval_duration", out JsonElement ped) && ped.TryGetInt64(out long pNs))
                    {
                        _officialPromptEvalMs = pNs / 1_000_000.0;
                    }
                    if (root.TryGetProperty("eval_count", out JsonElement ec) && ec.TryGetInt32(out int eCount))
                    {
                        _officialOutputTokens = eCount;
                    }
                    if (root.TryGetProperty("eval_duration", out JsonElement ed) && ed.TryGetInt64(out long eNs))
                    {
                        _officialEvalMs = eNs / 1_000_000.0;
                    }
                    if (root.TryGetProperty("load_duration", out JsonElement ld) && ld.TryGetInt64(out long lNs))
                    {
                        _officialLoadMs = lNs / 1_000_000.0;
                    }
                    if (root.TryGetProperty("total_duration", out JsonElement td) && td.TryGetInt64(out long tNs))
                    {
                        _officialTotalMs = tNs / 1_000_000.0;
                    }
                }
            }
            catch
            {
                // Ignore malformed JSON lines
            }
        }

        private void UpdateWindowSpeed(double elapsedMs, int tokens)
        {
            _window.Enqueue((elapsedMs, tokens));
            while (_window.Count > 2 && elapsedMs - _window.Peek().ElapsedMs > 1000.0)
            {
                _window.Dequeue();
            }

            if (_window.Count >= 2)
            {
                var oldest = _window.Peek();
                double dtSec = (elapsedMs - oldest.ElapsedMs) / 1000.0;
                int dTok = tokens - oldest.TotalEstimatedTokens;
                if (dtSec > 0.05 && dTok >= 0)
                {
                    _currentTokPerSec = dTok / dtSec;
                    if (_currentTokPerSec > _maxTokPerSec)
                    {
                        _maxTokPerSec = _currentTokPerSec;
                    }
                }
            }
        }

        public InferenceTelemetrySnapshot ToSnapshot(InferenceExecutionState state, double elapsedMs, string? error = null)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string target = $"{ModelName} ({RequestId})";

            MetricValue<int> inputTokens = _officialPromptTokens.HasValue
                ? MetricValue<int>.Measured(_officialPromptTokens.Value, "Ollama API (prompt_eval_count)", "tokens", target, now)
                : MetricValue<int>.Unavailable("Ollama API", "tokens", target, "Reported upon completion", now);

            MetricValue<int> outputTokens = _officialOutputTokens.HasValue
                ? MetricValue<int>.Measured(_officialOutputTokens.Value, "Ollama API (eval_count)", "tokens", target, now)
                : (_estimatedOutputTokens > 0
                    ? MetricValue<int>.Estimated(_estimatedOutputTokens, "Detailed Proxy BPE Estimator", "tokens", target, _estimator.MethodDescription, now)
                    : MetricValue<int>.Unavailable("Detailed Proxy", "tokens", target, "No tokens generated yet", now));

            MetricValue<double> avgSpeed;
            if (_officialOutputTokens.HasValue && _officialEvalMs is > 0)
            {
                double tps = _officialOutputTokens.Value / (_officialEvalMs.Value / 1000.0);
                avgSpeed = MetricValue<double>.Derived(tps, "Ollama API (eval_count / eval_duration)", "tok/s", target, now);
                if (tps > _maxTokPerSec)
                {
                    _maxTokPerSec = tps;
                }
            }
            else if (_estimatedOutputTokens > 0 && _ttftMs.HasValue && elapsedMs > _ttftMs.Value + 20)
            {
                double genSec = (elapsedMs - _ttftMs.Value) / 1000.0;
                double estAvg = _estimatedOutputTokens / genSec;
                avgSpeed = MetricValue<double>.Estimated(estAvg, "Detailed Proxy BPE Estimator", "tok/s", target, _estimator.MethodDescription, now);
            }
            else
            {
                avgSpeed = MetricValue<double>.Unavailable("Detailed Proxy", "tok/s", target, "Awaiting generation samples", now);
            }

            MetricValue<double> curSpeed = _currentTokPerSec > 0 && state == InferenceExecutionState.Generating
                ? MetricValue<double>.Estimated(_currentTokPerSec, "Detailed Proxy 1s sliding window", "tok/s", target, _estimator.MethodDescription, now)
                : (state == InferenceExecutionState.Completed && avgSpeed.IsAvailable
                    ? avgSpeed
                    : MetricValue<double>.Unavailable("Detailed Proxy", "tok/s", target, "Not actively streaming", now));

            MetricValue<double> maxSpeed = _maxTokPerSec > 0
                ? MetricValue<double>.Estimated(_maxTokPerSec, "Detailed Proxy peak window", "tok/s", target, _estimator.MethodDescription, now)
                : MetricValue<double>.Unavailable("Detailed Proxy", "tok/s", target, "No peak recorded", now);

            MetricValue<double> promptSpeed = (_officialPromptTokens.HasValue && _officialPromptEvalMs is > 0)
                ? MetricValue<double>.Derived(_officialPromptTokens.Value / (_officialPromptEvalMs.Value / 1000.0), "Ollama API (prompt_eval_count / prompt_eval_duration)", "tok/s", target, now)
                : MetricValue<double>.Unavailable("Ollama API", "tok/s", target, "Reported upon completion", now);

            MetricValue<double> ttft = _ttftMs.HasValue
                ? MetricValue<double>.Measured(_ttftMs.Value, "Detailed Proxy (first stream token)", "ms", target, now)
                : MetricValue<double>.Unavailable("Detailed Proxy", "ms", target, "Awaiting first token", now);

            MetricValue<double> firstVisible = _firstVisibleMs.HasValue
                ? MetricValue<double>.Measured(_firstVisibleMs.Value, "Detailed Proxy (first non-thinking content)", "ms", target, now)
                : MetricValue<double>.Unavailable("Detailed Proxy", "ms", target, "Awaiting visible answer content", now);

            MetricValue<double> loadDur = _officialLoadMs.HasValue
                ? MetricValue<double>.Measured(_officialLoadMs.Value, "Ollama API (load_duration)", "ms", target, now)
                : MetricValue<double>.Unavailable("Ollama API", "ms", target, "Reported upon completion", now);

            MetricValue<double> totalDur = _officialTotalMs.HasValue
                ? MetricValue<double>.Measured(_officialTotalMs.Value, "Ollama API (total_duration)", "ms", target, now)
                : MetricValue<double>.Measured(elapsedMs, "Detailed Proxy Stopwatch", "ms", target, now);

            return new InferenceTelemetrySnapshot(
                RequestId,
                ModelName,
                EndpointPath,
                state,
                StartedAtUtc,
                state is InferenceExecutionState.Completed or InferenceExecutionState.Cancelled or InferenceExecutionState.Failed ? now : null,
                curSpeed,
                avgSpeed,
                maxSpeed,
                promptSpeed,
                inputTokens,
                outputTokens,
                ttft,
                firstVisible,
                loadDur,
                totalDur,
                true,
                error);
        }
    }
}
