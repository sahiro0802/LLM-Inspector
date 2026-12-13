using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using LlmInspector.Core.Services;
using LlmInspector.Ollama;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace LlmInspector.Tests;

public sealed class CoreAndOllamaUnitTests
{
    [Fact]
    public void MetricValue_SupportsAllFiveReliabilityStates()
    {
        var m = MetricValue<double>.Measured(42.5, "NVML", "%", "GPU0");
        var d = MetricValue<double>.Derived(50.0, "Ratio", "%", "Model");
        var e = MetricValue<int>.Estimated(12, "BPE", "tokens", "Req1", "cl100k_base");
        var u = MetricValue<double>.Unavailable("Thermal", "°C", "CPU", "Not exposed");
        var s = m.AsStale("Connection lost");

        Assert.Equal(MetricReliability.Measured, m.Reliability);
        Assert.Equal("[M]", m.Reliability.ToShortTag());
        Assert.Equal(MetricReliability.Derived, d.Reliability);
        Assert.Equal(MetricReliability.Estimated, e.Reliability);
        Assert.Equal(MetricReliability.Unavailable, u.Reliability);
        Assert.False(u.IsAvailable);
        Assert.Equal("Unavailable", u.Format());
        Assert.Equal(MetricReliability.Stale, s.Reliability);
        Assert.True(s.IsAvailable);
    }

    [Fact]
    public void RingBuffer_CapsMemoryAtFixedCapacity()
    {
        var rb = new RingBuffer<int>(3);
        rb.Add(1);
        rb.Add(2);
        rb.Add(3);
        rb.Add(4);
        rb.Add(5);

        Assert.Equal(3, rb.Count);
        Assert.Equal([3, 4, 5], rb.ToArray());
    }

    [Fact]
    public void PrivacySanitizer_RedactsPathsIpsAndTokens()
    {
        string sample = @"Endpoint http://100.64.12.34:11434 at C:\Users\alice\models\test.gguf with Bearer secret123token";
        string sanitized = PrivacySanitizer.Sanitize(sample);

        Assert.DoesNotContain("100.64.12.34", sanitized);
        Assert.DoesNotContain(@"C:\Users\alice", sanitized);
        Assert.DoesNotContain("secret123token", sanitized);
        Assert.Contains("<PRIVATE_IP>", sanitized);
        Assert.Contains("<REDACTED>", sanitized);
    }

    [Fact]
    public void ExportService_GeneratesValidCsvAndJson()
    {
        var entry = new InferenceHistoryEntry(
            "req1",
            "qwen2.5-coder:3b",
            "/api/generate",
            InferenceExecutionState.Completed,
            DateTimeOffset.UtcNow.AddSeconds(-2),
            DateTimeOffset.UtcNow,
            MetricValue<int>.Measured(10, "Ollama", "tokens", "qwen2.5-coder:3b"),
            MetricValue<int>.Measured(20, "Ollama", "tokens", "qwen2.5-coder:3b"),
            MetricValue<double>.Derived(100.0, "Ollama", "tok/s", "qwen2.5-coder:3b"),
            MetricValue<double>.Estimated(110.0, "Proxy", "tok/s", "qwen2.5-coder:3b", "window"),
            MetricValue<double>.Derived(500.0, "Ollama", "tok/s", "qwen2.5-coder:3b"),
            MetricValue<double>.Measured(45.0, "Proxy", "ms", "qwen2.5-coder:3b"),
            MetricValue<double>.Measured(45.0, "Proxy", "ms", "qwen2.5-coder:3b"),
            MetricValue<double>.Measured(10.0, "Ollama", "ms", "qwen2.5-coder:3b"),
            MetricValue<double>.Measured(250.0, "Ollama", "ms", "qwen2.5-coder:3b"),
            null);

        string csv = ExportService.ExportHistoryToCsv([entry]);
        string json = ExportService.ExportHistoryToJson([entry]);

        Assert.Contains("qwen2.5-coder:3b", csv);
        Assert.Contains("100.00", csv);
        Assert.Contains("\"RequestId\": \"req1\"", json);
    }

    [Theory]
    [InlineData("0.0.0.0:11434", "http://127.0.0.1:11434")]
    [InlineData(":11434", "http://127.0.0.1:11434")]
    [InlineData("100.64.1.2:11434", "http://100.64.1.2:11434")]
    [InlineData("http://127.0.0.1:11434/", "http://127.0.0.1:11434")]
    public void OllamaDiscovery_NormalizesHostPatterns(string raw, string expected)
    {
        Assert.Equal(expected, OllamaDiscoveryService.NormalizeBaseUrl(raw));
    }

    [Fact]
    public void OllamaLogParser_ParsesOffloadAndKvAndHandlesRotation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "llm-inspector-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string logPath = Path.Combine(tempDir, "server.log");
            string nowIso = DateTimeOffset.UtcNow.ToString("O");
            File.WriteAllText(logPath, $"""
                time={nowIso} level=INFO source=server.go:100 msg="loading model tensors"
                load_tensors: offloaded 29/29 layers to GPU
                llama_kv_cache:      CUDA0 KV buffer size =    64.00 MiB
                srv    load_model: initializing, n_slots = 1, n_ctx_slot = 4096, kv_unified = 'false'
                """);

            var parser = new OllamaLogParser(tempDir);
            ParsedModelLoadLog? parsed = parser.ReadLatestLoadInfo();

            Assert.NotNull(parsed);
            Assert.Equal(29, parsed.GpuOffloadedLayers);
            Assert.Equal(29, parsed.TotalLayers);
            Assert.Equal(64L * 1024 * 1024, parsed.KvCacheBytes);
            Assert.Equal(4096, parsed.ContextSlotSize);

            // Simulate rotation (smaller file with new offload)
            File.WriteAllText(logPath, $"""
                time={nowIso} level=INFO source=server.go:100 msg="loading model tensors"
                load_tensors: offloaded 12/40 layers to GPU
                """);

            ParsedModelLoadLog? rotated = parser.ReadLatestLoadInfo();
            Assert.NotNull(rotated);
            Assert.Equal(12, rotated.GpuOffloadedLayers);
            Assert.Equal(40, rotated.TotalLayers);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void BpeTokenEstimator_DoesNotEqualChunkCount()
    {
        var estimator = new BpeTokenEstimator();
        string longText = "The quick brown fox jumps over the lazy dog repeatedly in a single chunk.";
        int count = estimator.EstimateTokenCount(longText);
        Assert.True(count > 5, $"Expected > 5 BPE tokens, got {count}");
        Assert.Equal(0, estimator.EstimateTokenCount(""));
    }

    [Fact]
    public async Task OllamaInferenceProxy_StreamsTracksAndFinalizesWithOfficialMetrics()
    {
        // Start a mock Ollama upstream server
        int upstreamPort = GetFreePort();
        int proxyPort = GetFreePort();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{upstreamPort}");
        await using WebApplication upstream = builder.Build();

        upstream.MapPost("/api/generate", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            string reqBody = await reader.ReadToEndAsync(ctx.RequestAborted);
            if (reqBody.Contains("mock-slow"))
            {
                await Task.Delay(5000, ctx.RequestAborted);
                return;
            }

            ctx.Response.ContentType = "application/x-ndjson";
            // Chunk 1: thinking only
            await ctx.Response.WriteAsync("{\"model\":\"mock-model\",\"thinking\":\"Let me think...\",\"done\":false}\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            await Task.Delay(40, ctx.RequestAborted);

            // Chunk 2: visible answer
            await ctx.Response.WriteAsync("{\"model\":\"mock-model\",\"response\":\"Hello world! \",\"done\":false}\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            await Task.Delay(40, ctx.RequestAborted);

            // Chunk 3: done with official counts
            await ctx.Response.WriteAsync("{\"model\":\"mock-model\",\"response\":\"Done.\",\"done\":true,\"prompt_eval_count\":15,\"prompt_eval_duration\":15000000,\"eval_count\":20,\"eval_duration\":200000000,\"load_duration\":5000000,\"total_duration\":250000000}\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        });

        upstream.MapPost("/api/slow", async (HttpContext ctx) =>
        {
            await Task.Delay(5000, ctx.RequestAborted);
        });

        await upstream.StartAsync();

        await using var proxy = new OllamaInferenceProxy();
        var completedTcs = new TaskCompletionSource<InferenceHistoryEntry>();
        proxy.InferenceCompleted += (_, entry) => completedTcs.TrySetResult(entry);

        await proxy.StartAsync($"http://127.0.0.1:{proxyPort}", $"http://127.0.0.1:{upstreamPort}");

        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using HttpResponseMessage resp = await client.PostAsJsonAsync(
            $"http://127.0.0.1:{proxyPort}/api/generate",
            new { model = "mock-model", prompt = "SECRET_PROMPT_DO_NOT_STORE", stream = true });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        string body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("Hello world!", body);

        InferenceHistoryEntry historyEntry = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("mock-model", historyEntry.ModelName);
        Assert.Equal(InferenceExecutionState.Completed, historyEntry.FinalState);
        Assert.Equal(15, historyEntry.InputTokens.Value);
        Assert.Equal(MetricReliability.Measured, historyEntry.InputTokens.Reliability);
        Assert.Equal(20, historyEntry.OutputTokens.Value);
        Assert.Equal(MetricReliability.Measured, historyEntry.OutputTokens.Reliability);
        Assert.InRange(historyEntry.AverageTokensPerSec.Value, 99.0, 101.0); // 20 / 0.2s = 100 tok/s
        Assert.True(historyEntry.TimeToFirstVisibleAnswerMs.Value >= historyEntry.TtftMs.Value);

        // Verify prompt text is NOT stored in exported JSON
        string exported = ExportService.ExportHistoryToJson(proxy.History);
        Assert.DoesNotContain("SECRET_PROMPT_DO_NOT_STORE", exported);

        // Verify cancellation pass-through
        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await client.PostAsJsonAsync(
                $"http://127.0.0.1:{proxyPort}/api/generate",
                new { model = "mock-slow", prompt = "slow", stream = true },
                cancelCts.Token);
        });

        await Task.Delay(150);
        Assert.Contains(proxy.History, h => h.FinalState == InferenceExecutionState.Cancelled || h.FinalState == InferenceExecutionState.Failed);

        await proxy.StopAsync();
        await upstream.StopAsync();
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
