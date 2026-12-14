using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Ollama;

public sealed class OllamaInferenceProxy : IInferenceProxyService
{
    private const long MaxRequestBodyBytes = 32L * 1024 * 1024;
    private const int MaxConcurrentRequests = 32;

    private readonly ITokenEstimatorFactory _tokenizerFactory;
    private readonly ConcurrentDictionary<string, InferenceTelemetrySnapshot> _activeRequests = new();
    private readonly RingBuffer<InferenceHistoryEntry> _history = new(500);
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly ConcurrentDictionary<long, Task> _pendingHandlers = new();
    private long _nextHandlerId;
    private readonly SemaphoreSlim _concurrencyGate = new(MaxConcurrentRequests, MaxConcurrentRequests);

    private HttpListener? _listener;
    private HttpClient? _upstreamClient;
    private CancellationTokenSource? _acceptCts;
    private Task? _acceptLoopTask;
    private int _listenPort;
    private bool _disposed;

    public event EventHandler<InferenceTelemetrySnapshot>? ActiveInferenceUpdated;
    public event EventHandler<InferenceHistoryEntry>? InferenceCompleted;
    public Action<string, int, DateTimeOffset>? OnContextUsageObserved { get; set; }

    public bool IsRunning { get; private set; }
    public string ListenUrl { get; private set; } = "http://127.0.0.1:11435";
    public string UpstreamUrl { get; private set; } = "http://127.0.0.1:11434";

    public IReadOnlyList<InferenceTelemetrySnapshot> ActiveRequests => _activeRequests.Values.OrderByDescending(r => r.StartedAtUtc).ToList();
    public IReadOnlyList<InferenceHistoryEntry> History => _history.ToArray().Reverse().ToList();

    public OllamaInferenceProxy(ITokenEstimatorFactory? tokenizerFactory = null)
    {
        _tokenizerFactory = tokenizerFactory ?? new ModelSpecificTokenizerFactory();
    }

    public async Task StartAsync(string listenUrl, string upstreamUrl, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                await StopInternalAsync().ConfigureAwait(false);
            }

            (string normalizedListen, int port) = ValidateAndNormalizeLoopbackUrl(listenUrl);
            _listenPort = port;
            ListenUrl = normalizedListen;
            UpstreamUrl = upstreamUrl.TrimEnd('/');

            _upstreamClient = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            var listener = new HttpListener();
            listener.Prefixes.Add($"{normalizedListen}/");
            try { listener.Start(); }
            catch
            {
                listener.Close();
                _upstreamClient.Dispose();
                _upstreamClient = null;
                throw;
            }

            _listener = listener;
            _acceptCts = new CancellationTokenSource();
            CancellationToken ct = _acceptCts.Token;
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, ct), ct);
            IsRunning = true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void ClearHistory() => _history.Clear();

    public static (string NormalizedUrl, int Port) ValidateAndNormalizeLoopbackUrl(string listenUrl)
    {
        if (string.IsNullOrWhiteSpace(listenUrl))
        {
            throw new InvalidOperationException("Listen URL cannot be empty.");
        }

        if (!Uri.TryCreate(listenUrl.Trim().TrimEnd('/'), UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidOperationException($"Invalid Listen URL: {listenUrl}");
        }

        if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only http:// loopback binding is supported for the local proxy.");
        }

        string host = uri.Host;
        bool isLoopback = host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                       || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);

        if (!isLoopback)
        {
            throw new InvalidOperationException(
                $"Refusing non-loopback bind '{host}'. Detailed Proxy Mode strictly restricts binding to 127.0.0.1 or localhost.");
        }

        int port = uri.Port > 0 ? uri.Port : 11435;
        return ($"http://{host}:{port}", port);
    }

    private async Task StopInternalAsync()
    {
        IsRunning = false;

        if (_acceptCts is not null)
        {
            _acceptCts.Cancel();
        }

        if (_listener is not null)
        {
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch
            {
            }
            _listener = null;
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }
            _acceptLoopTask = null;
        }

        // Accept loop is finished, so no new handlers can be registered.
        // Cancel/close upstream connections before draining all outstanding handlers.
        _upstreamClient?.CancelPendingRequests();
        try { await Task.WhenAll(_pendingHandlers.Values.ToArray()).ConfigureAwait(false); }
        catch { /* Handler failures are isolated from the listener lifecycle. */ }
        _pendingHandlers.Clear();

        _acceptCts?.Dispose();
        _acceptCts = null;

        _upstreamClient?.Dispose();
        _upstreamClient = null;
        _activeRequests.Clear();
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            long id = Interlocked.Increment(ref _nextHandlerId);
            Task handler = Task.Run(() => HandleContextSafelyAsync(ctx, ct));
            _pendingHandlers[id] = handler;
            _ = handler.ContinueWith(completed =>
            {
                _ = completed.Exception; // Observe faults before dropping the task.
                _pendingHandlers.TryRemove(id, out _);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task HandleContextSafelyAsync(HttpListenerContext ctx, CancellationToken serverCt)
    {
        if (!_concurrencyGate.Wait(0))
        {
            await WriteErrorResponseAsync(ctx.Response, 429, "Too Many Requests: proxy concurrency limit reached.");
            return;
        }

        try
        {
            await HandleProxyRequestAsync(ctx, serverCt);
        }
        catch
        {
            try
            {
                ctx.Response.Abort();
            }
            catch
            {
            }
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private async Task HandleProxyRequestAsync(HttpListenerContext ctx, CancellationToken serverCt)
    {
        HttpListenerRequest req = ctx.Request;
        HttpListenerResponse resp = ctx.Response;

        if (_upstreamClient is null)
        {
            await WriteErrorResponseAsync(resp, 503, "Proxy upstream not initialized.");
            return;
        }

        // Security 1: Validate Host header (DNS rebinding protection)
        if (!IsAllowedHostHeader(req.Headers["Host"], _listenPort))
        {
            await WriteErrorResponseAsync(resp, 403, "Forbidden: invalid Host header.");
            return;
        }

        // Security 2: Validate Origin header if present (CORS protection)
        string? origin = req.Headers["Origin"];
        if (!string.IsNullOrEmpty(origin) && !IsAllowedLoopbackOrigin(origin))
        {
            await WriteErrorResponseAsync(resp, 403, "Forbidden: cross-origin request rejected.");
            return;
        }

        // Security 3: Enforce body size limit (DoS protection)
        if (req.ContentLength64 > MaxRequestBodyBytes)
        {
            await WriteErrorResponseAsync(resp, 413, "Payload Too Large.");
            return;
        }

        string path = req.Url?.AbsolutePath ?? "/";
        string query = req.Url?.Query ?? "";
        string targetUri = $"{UpstreamUrl}{path}{query}";

        bool isInferenceEndpoint =
            path.Equals("/api/generate", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/chat", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/v1/chat/completions", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/v1/completions", StringComparison.OrdinalIgnoreCase);

        byte[]? requestBytes = null;
        string modelName = "unknown";

        if (req.HasEntityBody)
        {
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            long totalRead = 0;
            int read;
            while ((read = await req.InputStream.ReadAsync(buf, serverCt)) > 0)
            {
                totalRead += read;
                if (totalRead > MaxRequestBodyBytes)
                {
                    await WriteErrorResponseAsync(resp, 413, "Payload Too Large.");
                    return;
                }
                ms.Write(buf, 0, read);
            }
            requestBytes = ms.ToArray();

            if (isInferenceEndpoint && requestBytes.Length > 0)
            {
                modelName = TryExtractModelName(requestBytes) ?? "unknown";
            }
        }

        using var upstreamReq = new HttpRequestMessage(new HttpMethod(req.HttpMethod), targetUri);
        if (requestBytes is not null)
        {
            upstreamReq.Content = new ByteArrayContent(requestBytes);
            if (!string.IsNullOrEmpty(req.ContentType))
            {
                upstreamReq.Content.Headers.TryAddWithoutValidation("Content-Type", req.ContentType);
            }
        }

        // Forward non-hop-by-hop headers transparently without storing credentials
        foreach (string? key in req.Headers.AllKeys)
        {
            if (string.IsNullOrEmpty(key) ||
                key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[]? values = req.Headers.GetValues(key);
            if (values is not null)
            {
                upstreamReq.Headers.TryAddWithoutValidation(key, values);
            }
        }

        if (!isInferenceEndpoint)
        {
            await ForwardNonInferenceAsync(resp, upstreamReq, serverCt);
            return;
        }

        await ForwardAndMeasureInferenceAsync(resp, upstreamReq, modelName, path, serverCt);
    }

    private async Task ForwardNonInferenceAsync(HttpListenerResponse clientResp, HttpRequestMessage upstreamReq, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage upstreamResp = await _upstreamClient!.SendAsync(
                upstreamReq,
                HttpCompletionOption.ResponseHeadersRead,
                ct);

            clientResp.StatusCode = (int)upstreamResp.StatusCode;
            CopyResponseHeaders(upstreamResp, clientResp);
            clientResp.SendChunked = true;

            await using Stream upstreamStream = await upstreamResp.Content.ReadAsStreamAsync(ct);
            await upstreamStream.CopyToAsync(clientResp.OutputStream, ct);
            clientResp.Close();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await WriteErrorResponseAsync(clientResp, 502, $"Upstream Ollama error: {ex.Message}");
        }
    }

    private async Task ForwardAndMeasureInferenceAsync(
        HttpListenerResponse clientResp,
        HttpRequestMessage upstreamReq,
        string modelName,
        string endpointPath,
        CancellationToken serverCt)
    {
        string requestId = Guid.NewGuid().ToString("N")[..8];
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;

        // Include tokenizer setup in proxy-observed request latency.
        var sw = Stopwatch.StartNew();
        ITokenEstimator estimator = await _tokenizerFactory.GetEstimatorAsync(UpstreamUrl, modelName, serverCt);

        var tracker = new ActiveInferenceTracker(requestId, modelName, endpointPath, startedAt, estimator);
        UpdateActive(tracker.ToSnapshot(InferenceExecutionState.ProcessingPrompt, sw.Elapsed.TotalMilliseconds));

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);

        try
        {
            using HttpResponseMessage upstreamResp = await _upstreamClient!.SendAsync(
                upstreamReq,
                HttpCompletionOption.ResponseHeadersRead,
                linkedCts.Token);

            clientResp.StatusCode = (int)upstreamResp.StatusCode;
            CopyResponseHeaders(upstreamResp, clientResp);
            clientResp.SendChunked = true;

            if (!upstreamResp.IsSuccessStatusCode)
            {
                byte[] errBytes = await upstreamResp.Content.ReadAsByteArrayAsync(linkedCts.Token);
                await clientResp.OutputStream.WriteAsync(errBytes, linkedCts.Token);
                clientResp.Close();
                FinalizeTracker(tracker, InferenceExecutionState.Failed, sw.Elapsed.TotalMilliseconds, $"HTTP {(int)upstreamResp.StatusCode}");
                return;
            }

            await using Stream upstreamStream = await upstreamResp.Content.ReadAsStreamAsync(linkedCts.Token);
            using var reader = new StreamReader(upstreamStream, Encoding.UTF8);

            bool nativeEndpoint = endpointPath.Equals("/api/generate", StringComparison.OrdinalIgnoreCase)
                || endpointPath.Equals("/api/chat", StringComparison.OrdinalIgnoreCase);
            bool isSse = upstreamResp.Content.Headers.ContentType?.MediaType == "text/event-stream";
            bool sawSseDone = false;
            DateTimeOffset lastEmit = DateTimeOffset.UtcNow;

            while (!linkedCts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(linkedCts.Token);
                if (line is null)
                {
                    break;
                }

                // Timestamp receipt before downstream write/flush can add delay.
                double chunkElapsedMs = sw.Elapsed.TotalMilliseconds;
                byte[] lineBytes = Encoding.UTF8.GetBytes(line + "\n");
                try
                {
                    await clientResp.OutputStream.WriteAsync(lineBytes, linkedCts.Token);
                    await clientResp.OutputStream.FlushAsync(linkedCts.Token);
                }
                catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
                {
                    // Downstream client disconnected/cancelled
                    linkedCts.Cancel();
                    FinalizeTracker(tracker, InferenceExecutionState.Cancelled, sw.Elapsed.TotalMilliseconds, "Client disconnected");
                    return;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                string jsonPayload = line.StartsWith("data:", StringComparison.Ordinal)
                    ? line["data:".Length..].Trim()
                    : line.Trim();

                if (line.StartsWith("data:", StringComparison.Ordinal)) isSse = true;
                if (jsonPayload == "[DONE]")
                {
                    sawSseDone = true;
                    continue;
                }

                tracker.ProcessStreamChunk(jsonPayload, chunkElapsedMs, nativeEndpoint, isSse || upstreamResp.Content.Headers.ContentType?.MediaType == "application/x-ndjson");

                DateTimeOffset now = DateTimeOffset.UtcNow;
                if ((now - lastEmit).TotalMilliseconds >= 100 || tracker.IsCompletedByUpstream)
                {
                    lastEmit = now;
                    UpdateActive(tracker.ToSnapshot(
                        InferenceExecutionState.Generating,
                        sw.Elapsed.TotalMilliseconds));
                }
            }

            clientResp.Close();

            bool missingCompletion = nativeEndpoint ? !tracker.IsCompletedByUpstream
                : isSse ? !sawSseDone : !tracker.IsCompletedByUpstream;
            InferenceExecutionState finalState = linkedCts.IsCancellationRequested
                ? InferenceExecutionState.Cancelled
                : missingCompletion || tracker.HasUpstreamError ? InferenceExecutionState.Failed : InferenceExecutionState.Completed;
            string? error = finalState == InferenceExecutionState.Failed
                ? tracker.HasUpstreamError ? "Upstream reported an error."
                    : nativeEndpoint ? "Upstream ended without done:true."
                    : "Upstream ended without an OpenAI completion marker."
                : null;
            FinalizeTracker(tracker, finalState, sw.Elapsed.TotalMilliseconds, error);
        }
        catch (OperationCanceledException)
        {
            FinalizeTracker(tracker, InferenceExecutionState.Cancelled, sw.Elapsed.TotalMilliseconds, "Cancelled");
            try { clientResp.Abort(); } catch { }
        }
        catch (Exception ex)
        {
            FinalizeTracker(tracker, InferenceExecutionState.Failed, sw.Elapsed.TotalMilliseconds, ex.Message);
            await WriteErrorResponseAsync(clientResp, 502, $"Proxy error: {ex.Message}");
        }
    }

    private static bool IsAllowedHostHeader(string? hostHeader, int expectedPort)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return false;
        }

        string h = hostHeader.Trim();
        return h.Equals($"127.0.0.1:{expectedPort}", StringComparison.OrdinalIgnoreCase)
            || h.Equals($"localhost:{expectedPort}", StringComparison.OrdinalIgnoreCase)
            || h.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || h.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllowedLoopbackOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WriteErrorResponseAsync(HttpListenerResponse resp, int statusCode, string message)
    {
        try
        {
            resp.StatusCode = statusCode;
            resp.ContentType = "text/plain; charset=utf-8";
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            await resp.OutputStream.WriteAsync(bytes);
            resp.Close();
        }
        catch
        {
        }
    }

    private static void CopyResponseHeaders(HttpResponseMessage upstream, HttpListenerResponse target)
    {
        if (upstream.Content.Headers.ContentType is not null)
        {
            target.ContentType = upstream.Content.Headers.ContentType.ToString();
        }

        foreach (var h in upstream.Headers)
        {
            if (h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Server", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                target.Headers[h.Key] = string.Join(", ", h.Value);
            }
            catch
            {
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

        if (finalState == InferenceExecutionState.Completed && !finalSnap.EndpointPath.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase) && finalSnap.InputTokens.Reliability == MetricReliability.Measured && finalSnap.OutputTokens.Reliability == MetricReliability.Measured)
        {
            int totalCtx = finalSnap.InputTokens.Value + finalSnap.OutputTokens.Value;
            OnContextUsageObserved?.Invoke(finalSnap.ModelName, totalCtx, DateTimeOffset.UtcNow);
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
        await StopAsync().ConfigureAwait(false);
        if (_tokenizerFactory is IDisposable d)
        {
            d.Dispose();
        }
        _lifecycleLock.Dispose();
        _concurrencyGate.Dispose();
    }

    private sealed class ActiveInferenceTracker
    {
        private readonly ITokenEstimator _estimator;
        private readonly BoundedLiveTokenCounter _counter;
        private readonly Queue<(double ElapsedMs, int TotalEstimatedTokens)> _window = new();

        private double? _ttftMs;
        private double? _firstVisibleMs;
        private double? _currentTokPerSec;
        private double _lastSpeedAtMs;
        private double _maxTokPerSec;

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
        public bool HasUpstreamError { get; private set; }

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
            _counter = new BoundedLiveTokenCounter(estimator);
        }

        public void ProcessStreamChunk(string jsonPayload, double elapsedMs, bool nativeEndpoint, bool isStreaming)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(jsonPayload);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (root.TryGetProperty("error", out JsonElement errorEl) && errorEl.ValueKind != JsonValueKind.Null)
                    HasUpstreamError = true;

                string? visiblePiece = null;
                string? thinkingPiece = null;

                if (root.TryGetProperty("response", out JsonElement respEl) && respEl.ValueKind == JsonValueKind.String)
                {
                    visiblePiece = respEl.GetString();
                }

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

                if (root.TryGetProperty("thinking", out JsonElement genThinkEl) && genThinkEl.ValueKind == JsonValueKind.String)
                {
                    thinkingPiece ??= genThinkEl.GetString();
                }

                if (!nativeEndpoint && root.TryGetProperty("choices", out JsonElement choicesEl) && choicesEl.ValueKind == JsonValueKind.Array && choicesEl.GetArrayLength() > 0)
                {
                    JsonElement first = choicesEl[0];
                    // A single text transcript cannot represent multiple choices.
                    if (choicesEl.GetArrayLength() > 1 ||
                        (first.TryGetProperty("index", out var index) && index.TryGetInt32(out int choiceIndex) && choiceIndex != 0))
                        _counter.Disable();
                    if (first.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
                        IsCompletedByUpstream = true;
                    if (first.TryGetProperty("text", out JsonElement textEl) && textEl.ValueKind == JsonValueKind.String)
                        visiblePiece = textEl.GetString();
                    if (first.TryGetProperty("delta", out JsonElement deltaEl) || first.TryGetProperty("message", out deltaEl))
                    {
                        if (deltaEl.TryGetProperty("content", out JsonElement dContent) && dContent.ValueKind == JsonValueKind.String)
                            visiblePiece = dContent.GetString();
                        if (deltaEl.TryGetProperty("reasoning_content", out JsonElement reasoning) && reasoning.ValueKind == JsonValueKind.String)
                            thinkingPiece = reasoning.GetString();
                    }
                }
                if (!nativeEndpoint && root.TryGetProperty("usage", out JsonElement usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (usage.TryGetProperty("prompt_tokens", out var input) && input.TryGetInt32(out int p) && p >= 0)
                        _officialPromptTokens = p;
                    if (usage.TryGetProperty("completion_tokens", out var output) && output.TryGetInt32(out int o) && o >= 0)
                        _officialOutputTokens = o;
                }

                bool hasAnyToken = !string.IsNullOrEmpty(visiblePiece) || !string.IsNullOrEmpty(thinkingPiece);
                if (hasAnyToken)
                {
                    if (isStreaming) _ttftMs ??= elapsedMs;
                    if (!string.IsNullOrEmpty(thinkingPiece))
                    {
                        _counter.Append(thinkingPiece);
                    }
                    if (!string.IsNullOrEmpty(visiblePiece))
                    {
                        if (isStreaming && _firstVisibleMs is null && !string.IsNullOrWhiteSpace(visiblePiece))
                        {
                            _firstVisibleMs = elapsedMs;
                        }
                        _counter.Append(visiblePiece);
                    }

                    if (isStreaming && _counter.TrySample(elapsedMs) && _counter.LastCount is int count)
                        UpdateWindowSpeed(elapsedMs, count);
                    if (_counter.IsUnavailable)
                    {
                        _window.Clear();
                        _currentTokPerSec = null;
                    }
                }

                if (nativeEndpoint && root.TryGetProperty("done", out JsonElement doneEl) && doneEl.ValueKind == JsonValueKind.True)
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
            }
        }

        private void UpdateWindowSpeed(double elapsedMs, int tokens)
        {
            _window.Enqueue((elapsedMs, tokens));
            while (_window.Count > 2 && elapsedMs - _window.Peek().ElapsedMs > 1000.0)
            {
                _window.Dequeue();
            }

            _currentTokPerSec = null;
            if (_window.Count >= 2)
            {
                var oldest = _window.Peek();
                double dtSec = (elapsedMs - oldest.ElapsedMs) / 1000.0;
                int dTok = tokens - oldest.TotalEstimatedTokens;
                if (dtSec > 0.05 && dTok >= 0)
                {
                    double speed = dTok / dtSec;
                    _currentTokPerSec = speed;
                    _lastSpeedAtMs = elapsedMs;
                    _maxTokPerSec = Math.Max(_maxTokPerSec, speed);
                }
            }
        }

        public InferenceTelemetrySnapshot ToSnapshot(InferenceExecutionState state, double elapsedMs, string? error = null)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string target = $"{ModelName} ({RequestId})";
            bool final = state is InferenceExecutionState.Completed or InferenceExecutionState.Cancelled or InferenceExecutionState.Failed;
            if (final && !_officialOutputTokens.HasValue) _counter.TrySample(elapsedMs, force: true);
            int? estimated = _counter.LastCount;
            string estimateNote = _estimator.MethodDescription + "; sampled at most every 200 ms; live estimate unavailable above 16384 UTF-16 chars";

            MetricValue<int> inputTokens = _officialPromptTokens.HasValue
                ? MetricValue<int>.Measured(_officialPromptTokens.Value, EndpointPath.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase) ? "OpenAI-compatible usage.prompt_tokens" : "Ollama API (prompt_eval_count)", "tokens", target, now)
                : MetricValue<int>.Unavailable("Ollama API", "tokens", target, "Reported upon completion", now);

            MetricValue<int> outputTokens = _officialOutputTokens.HasValue
                ? MetricValue<int>.Measured(_officialOutputTokens.Value, EndpointPath.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase) ? "OpenAI-compatible usage.completion_tokens" : "Ollama API (eval_count)", "tokens", target, now)
                : (estimated is int count
                    ? MetricValue<int>.Estimated(count, "Detailed Proxy BPE Estimator", "tokens", target, estimateNote, now)
                    : MetricValue<int>.Unavailable("Detailed Proxy", "tokens", target, _counter.IsUnavailable ? "Live estimation limit or failure; awaiting official count" : "No tokens generated yet", now));

            MetricValue<double> avgSpeed;
            if (_officialOutputTokens.HasValue && _officialEvalMs is > 0)
            {
                double tps = _officialOutputTokens.Value / (_officialEvalMs.Value / 1000.0);
                avgSpeed = MetricValue<double>.Derived(tps, "Ollama API (eval_count / eval_duration)", "tok/s", target, now);
            }
            else if (estimated is > 0 && _ttftMs.HasValue && elapsedMs > _ttftMs.Value + 20)
            {
                double genSec = (elapsedMs - _ttftMs.Value) / 1000.0;
                double estAvg = estimated.Value / genSec;
                avgSpeed = MetricValue<double>.Estimated(estAvg, "Detailed Proxy BPE Estimator", "tok/s", target, estimateNote, now);
            }
            else
            {
                avgSpeed = MetricValue<double>.Unavailable("Detailed Proxy", "tok/s", target, "Awaiting generation samples", now);
            }

            MetricValue<double> curSpeed = _currentTokPerSec is double current && state == InferenceExecutionState.Generating && elapsedMs - _lastSpeedAtMs <= 1000
                ? MetricValue<double>.Estimated(current, "Detailed Proxy 1s sliding window", "tok/s", target, estimateNote, now.AddMilliseconds(_lastSpeedAtMs - elapsedMs))
                : MetricValue<double>.Unavailable("Detailed Proxy", "tok/s", target, "Not actively streaming or insufficient samples", now);

            MetricValue<double> maxSpeed = _maxTokPerSec > 0
                ? MetricValue<double>.Estimated(_maxTokPerSec, "Detailed Proxy peak window", "tok/s", target, _estimator.MethodDescription, now)
                : MetricValue<double>.Unavailable("Detailed Proxy", "tok/s", target, "No peak recorded", now);

            MetricValue<double> promptSpeed = (_officialPromptTokens.HasValue && _officialPromptEvalMs is > 0)
                ? MetricValue<double>.Derived(_officialPromptTokens.Value / (_officialPromptEvalMs.Value / 1000.0), "Ollama API (prompt_eval_count / prompt_eval_duration)", "tok/s", target, now)
                : MetricValue<double>.Unavailable("Ollama API", "tok/s", target, "Reported upon completion", now);

            MetricValue<double> ttft = _ttftMs.HasValue
                ? MetricValue<double>.Measured(_ttftMs.Value, "Detailed Proxy (first received text chunk; includes tokenizer setup)", "ms", target, now)
                : MetricValue<double>.Unavailable("Detailed Proxy", "ms", target, "No streaming text timing observed", now);

            MetricValue<double> firstVisible = _firstVisibleMs.HasValue
                ? MetricValue<double>.Measured(_firstVisibleMs.Value, "Detailed Proxy (first visible non-thinking text)", "ms", target, now)
                : MetricValue<double>.Unavailable("Detailed Proxy", "ms", target, "No streaming visible text timing observed", now);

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
