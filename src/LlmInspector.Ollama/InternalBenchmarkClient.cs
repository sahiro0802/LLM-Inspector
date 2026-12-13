using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace LlmInspector.Ollama;

public sealed record BenchmarkRunResult(
    string ModelName,
    bool Success,
    int? PromptTokens,
    int? OutputTokens,
    double? EvalTokPerSec,
    double? PromptTokPerSec,
    double? LoadDurationMs,
    double? TotalDurationMs,
    double WallClockMs,
    string? Error);

/// <summary>
/// Built-in test client for running controlled inference tests via the local proxy or directly against Ollama.
/// </summary>
public sealed class InternalBenchmarkClient : IDisposable
{
    private readonly HttpClient _httpClient;

    public InternalBenchmarkClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(5) };
    }

    public async Task<BenchmarkRunResult> RunGenerateAsync(
        string endpointBaseUrl,
        string modelName,
        string prompt,
        int numPredict = 128,
        double temperature = 0.0,
        int seed = 42,
        CancellationToken cancellationToken = default)
    {
        string url = $"{endpointBaseUrl.TrimEnd('/')}/api/generate";
        var payload = new
        {
            model = modelName,
            prompt,
            stream = true,
            options = new
            {
                num_predict = numPredict,
                temperature,
                seed
            }
        };

        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(payload)
            };

            using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return new BenchmarkRunResult(modelName, false, null, null, null, null, null, null, sw.Elapsed.TotalMilliseconds, $"HTTP {(int)resp.StatusCode}");
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            int? promptTokens = null;
            int? outputTokens = null;
            double? evalTps = null;
            double? promptTps = null;
            double? loadMs = null;
            double? totalMs = null;

            while (!cancellationToken.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("done", out JsonElement doneEl) && doneEl.ValueKind == JsonValueKind.True)
                {
                    if (root.TryGetProperty("prompt_eval_count", out JsonElement pec) && pec.TryGetInt32(out int p)) promptTokens = p;
                    if (root.TryGetProperty("eval_count", out JsonElement ec) && ec.TryGetInt32(out int e)) outputTokens = e;
                    if (root.TryGetProperty("eval_duration", out JsonElement ed) && ed.TryGetInt64(out long ens) && ens > 0 && outputTokens.HasValue)
                        evalTps = outputTokens.Value / (ens / 1_000_000_000.0);
                    if (root.TryGetProperty("prompt_eval_duration", out JsonElement ped) && ped.TryGetInt64(out long pns) && pns > 0 && promptTokens.HasValue)
                        promptTps = promptTokens.Value / (pns / 1_000_000_000.0);
                    if (root.TryGetProperty("load_duration", out JsonElement ld) && ld.TryGetInt64(out long lns))
                        loadMs = lns / 1_000_000.0;
                    if (root.TryGetProperty("total_duration", out JsonElement td) && td.TryGetInt64(out long tns))
                        totalMs = tns / 1_000_000.0;
                }
            }

            return new BenchmarkRunResult(modelName, true, promptTokens, outputTokens, evalTps, promptTps, loadMs, totalMs, sw.Elapsed.TotalMilliseconds, null);
        }
        catch (OperationCanceledException)
        {
            return new BenchmarkRunResult(modelName, false, null, null, null, null, null, null, sw.Elapsed.TotalMilliseconds, "Cancelled");
        }
        catch (Exception ex)
        {
            return new BenchmarkRunResult(modelName, false, null, null, null, null, null, null, sw.Elapsed.TotalMilliseconds, ex.Message);
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
