using System.Globalization;
using System.Net;
using System.Text.Json;
using LlmInspector.Core.Metrics;

namespace LlmInspector.Core.Engines;

public enum ExternalEngineKind { LlamaCpp, LmStudio, Strata }

public sealed record ExternalEngineSnapshot(
    ExternalEngineKind Engine, DateTimeOffset TimestampUtc, string Status,
    IReadOnlyList<string> Models, IReadOnlyList<MetricValue<double>> Metrics,
    IReadOnlyList<string> Details);

/// <summary>Read-only, explicitly configured local engine adapters. No inference requests or content logging.</summary>
public sealed class ExternalEngineMonitor : IDisposable
{
    private const int MaxBody = 4 * 1024 * 1024;
    private readonly HttpClient _http;
    public ExternalEngineMonitor(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static Uri? NormalizeEndpoint(string? input)
    {
        if (!Uri.TryCreate(input?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        // Pin localhost to a literal, never resolve a user-provided DNS name.
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1")
            return new UriBuilder("http", "127.0.0.1", uri.Port).Uri;
        if (uri.Host == "[::1]") return new UriBuilder("http", "::1", uri.Port).Uri;
        return null;
    }

    public async Task<ExternalEngineSnapshot> PollAsync(ExternalEngineKind kind, string? endpoint, CancellationToken ct = default)
    {
        var uri = NormalizeEndpoint(endpoint);
        if (uri is null) return Empty(kind, "Disabled / invalid local URL");
        try
        {
            if (kind == ExternalEngineKind.LmStudio)
            {
                var models = await GetAsync(uri, "/api/v1/models", kind, ct).ConfigureAwait(false);
                if (models.Body is not null) return ParseLmStudio(models.Body, false);
                if (models.Status == 404 || models.Status == 405)
                {
                    var legacy = await GetAsync(uri, "/api/v0/models", kind, ct).ConfigureAwait(false);
                    if (legacy.Body is not null) return ParseLmStudio(legacy.Body, true);
                    return Empty(kind, Describe(legacy.Status));
                }
                return Empty(kind, Describe(models.Status));
            }
            var modelTask = GetAsync(uri, "/v1/models", kind, ct);
            var metricTask = GetAsync(uri, kind == ExternalEngineKind.Strata ? "/metrics?format=prometheus" : "/metrics", kind, ct);
            await Task.WhenAll(modelTask, metricTask).ConfigureAwait(false);
            var model = await modelTask.ConfigureAwait(false);
            var metrics = await metricTask.ConfigureAwait(false);
            if (model.Body is null && metrics.Body is null)
                return Empty(kind, $"Models: {Describe(model.Status)}; metrics: {Describe(metrics.Status)}");
            var snapshot = ParsePrometheus(kind, model.Body, metrics.Body);
            return snapshot with { Status = $"{snapshot.Status}; models HTTP {model.Status}; metrics HTTP {metrics.Status}" };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException or IOException or OperationCanceledException or FormatException)
        { return Empty(kind, "Unavailable / invalid response"); }
    }

    private async Task<(int Status, string? Body)> GetAsync(Uri endpoint, string path, ExternalEngineKind kind, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, path));
        request.Headers.Accept.ParseAdd(path.StartsWith("/metrics", StringComparison.Ordinal) ? "text/plain" : "application/json");
        // Optional tokens are inherited from the launching process, never stored or displayed.
        var key = Environment.GetEnvironmentVariable(kind switch
        {
            ExternalEngineKind.LlamaCpp => "LLM_INSPECTOR_LLAMACPP_TOKEN",
            ExternalEngineKind.LmStudio => "LLM_INSPECTOR_LMSTUDIO_TOKEN",
            _ => "LLM_INSPECTOR_STRATA_TOKEN"
        });
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode) return (status, null);
            if (response.Content.Headers.ContentLength > MaxBody) return (413, null);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var memory = new MemoryStream();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (memory.Length + count > MaxBody) return (413, null);
                memory.Write(buffer, 0, count);
            }
            return (status, System.Text.Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (0, null); }
        catch (HttpRequestException) { return (0, null); }
        catch (IOException) { return (0, null); }
    }

    private static string Describe(int status) => status switch
    {
        0 => "Offline / timeout", 401 or 403 => "Authentication required / denied",
        404 or 405 => "API not enabled / unsupported", 413 => "Response exceeds limit", _ => $"HTTP {status}"
    };

    private static ExternalEngineSnapshot Empty(ExternalEngineKind kind, string status) =>
        new(kind, DateTimeOffset.UtcNow, status, [], [], []);

    private static JsonElement Field(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;
    private static string? Text(JsonElement node, string key)
    {
        var value = Field(node, key);
        return value.ValueKind == JsonValueKind.String ? SafeLabel(value.GetString()) : null;
    }
    private static string? SafeLabel(string? value) => string.IsNullOrWhiteSpace(value) ? null :
        new string(value.Where(c => !char.IsControl(c)).Take(240).ToArray());
    private static double? Number(JsonElement node, string key)
    {
        var value = Field(node, key);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) && double.IsFinite(n) && n >= 0 ? n : null;
    }

    public static ExternalEngineSnapshot ParseLmStudio(string json, bool legacy)
    {
        using var doc = JsonDocument.Parse(json);
        var data = Field(doc.RootElement, legacy ? "data" : "models");
        if (data.ValueKind != JsonValueKind.Array) return Empty(ExternalEngineKind.LmStudio, "Unrecognized model response");
        var models = new List<string>();
        var details = new List<string>();
        var now = DateTimeOffset.UtcNow;
        var metrics = new List<MetricValue<double>>();
        int loaded = 0;
        bool complete = true;
        string source = legacy ? "/api/v0/models" : "/api/v1/models";
        foreach (var m in data.EnumerateArray().Take(128))
        {
            var id = Text(m, legacy ? "id" : "key");
            if (id is null) { complete = false; continue; }
            if (legacy)
            {
                var state = Text(m, "state");
                if (state == "loaded") { loaded++; models.Add(id); }
                else if (state != "not-loaded") complete = false;
                continue;
            }
            var instances = Field(m, "loaded_instances");
            if (instances.ValueKind != JsonValueKind.Array) { complete = false; continue; }
            foreach (var instance in instances.EnumerateArray().Take(128))
            {
                loaded++;
                if (models.Count >= 128) { complete = false; break; }
                string instanceId = Text(instance, "id") ?? id;
                models.Add(instanceId);
                var config = Field(instance, "config");
                if (Number(config, "context_length") is double ctx)
                    metrics.Add(MetricValue<double>.Measured(ctx, source, "tokens", instanceId, now, "Configured context length"));
                var quant = Text(Field(m, "quantization"), "name");
                if (quant is not null) details.Add($"{instanceId}: quantization {quant}");
                var offload = Field(config, "offload_kv_cache_to_gpu");
                if (offload.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    details.Add($"{instanceId}: KV cache GPU setting = {offload.GetBoolean()} (configuration, not bytes)");
            }
            if (instances.GetArrayLength() > 128) complete = false;
        }
        if (data.GetArrayLength() > 128) complete = false;
        metrics.Insert(0, complete ? MetricValue<double>.Derived(loaded, source, "instances", "LM Studio", now, "Loaded instances") :
            MetricValue<double>.Unavailable(source, "instances", "LM Studio", "Incomplete model list", now));
        metrics.Add(MetricValue<double>.Unavailable(source, "tok/s", "LM Studio", "Live throughput not exposed by model-list API", now));
        return new(ExternalEngineKind.LmStudio, now, $"Model API {(legacy ? "v0" : "v1")} reachable; {(complete ? "" : "partial list; ")}live tok/s unavailable", models, metrics, details);
    }

    // This adapter intentionally accepts only unlabelled single samples. Ambiguous labelled/duplicate series are unavailable.
    private static double? Sample(string? body, string key)
    {
        if (body is null) return null;
        double? result = null;
        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(key, StringComparison.Ordinal) || trimmed.Length <= key.Length) continue;
            char next = trimmed[key.Length];
            if (next == '{') return null;
            if (!char.IsWhiteSpace(next)) continue;
            var parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || result.HasValue || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value) || value < 0) return null;
            result = value;
        }
        return result;
    }

    public static ExternalEngineSnapshot ParsePrometheus(ExternalEngineKind kind, string? modelsJson, string? metricsBody)
    {
        var models = new List<string>();
        bool modelApi = false;
        if (modelsJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(modelsJson);
                var data = Field(doc.RootElement, "data");
                if (data.ValueKind == JsonValueKind.Array)
                {
                    modelApi = true;
                    foreach (var model in data.EnumerateArray().Take(128))
                        if (Text(model, "id") is string id) models.Add(id);
                }
            }
            catch (JsonException) { }
        }
        var now = DateTimeOffset.UtcNow;
        var metrics = new List<MetricValue<double>>();
        bool strata = kind == ExternalEngineKind.Strata;
        string target = strata ? "Strata" : "llama.cpp";
        bool recognized = false;
        void Add(string key, string label, string unit, double factor = 1)
        {
            double? n = Sample(metricsBody, key);
            if (n.HasValue && double.IsFinite(n.Value * factor) && (unit != "%" || n.Value * factor <= 100))
            {
                recognized = true;
                metrics.Add(factor == 1 ? MetricValue<double>.Measured(n.Value, $"/metrics: {key}", unit, target, now, label) :
                    MetricValue<double>.Derived(n.Value * factor, $"/metrics: {key}", unit, target, now, label));
            }
            else metrics.Add(MetricValue<double>.Unavailable($"/metrics: {key}", unit, target, label, now));
        }
        if (strata)
        {
            Add("strata:live_tok_s", "Engine-reported live generation", "tok/s");
            Add("vllm:num_requests_running", "Running requests", "requests");
            Add("vllm:kv_cache_usage_perc", "KV cache occupancy", "%", 100);
            Add("strata:ram_used_bytes", "Engine-reported RAM", "MiB", 1.0 / 1048576);
            Add("strata:live_prefill_tok_s_mean", "Engine-reported live prefill throughput", "tok/s");
            Add("strata:last_decode_tok_s", "Last request decode throughput (not live)", "tok/s");
            Add("strata:engine_max_context", "Engine context limit (not usage)", "tokens");
        }
        else
        {
            Add("llamacpp:predicted_tokens_seconds", "Server average generation throughput (not live per-request)", "tok/s");
            Add("llamacpp:prompt_tokens_seconds", "Server average prompt throughput", "tok/s");
            Add("llamacpp:requests_processing", "Processing requests", "requests");
            Add("llamacpp:requests_deferred", "Deferred requests", "requests");
            Add("llamacpp:kv_cache_usage_ratio", "KV cache occupancy", "%", 100);
            Add("llamacpp:tokens_predicted_total", "Server cumulative generated tokens", "tokens");
        }
        return new(kind, now, recognized ? "Recognized metrics; configured adapter" : modelApi ? "Model API reachable; engine identity / metrics unconfirmed" : "Unavailable / unrecognized API",
            models, metrics, ["Model IDs are advertised by the server; not proof of GPU placement.", "Per-model GPU/CPU offload and TTFT: Unavailable"]);
    }

    public void Dispose() => _http.Dispose();
}
