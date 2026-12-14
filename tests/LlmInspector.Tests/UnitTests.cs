using System.Net;
using System.Net.Http.Json;
using System.Text;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using LlmInspector.Core.Services;
using LlmInspector.Ollama;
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
            "qwen3:0.6b",
            "/api/generate",
            InferenceExecutionState.Completed,
            DateTimeOffset.UtcNow.AddSeconds(-2),
            DateTimeOffset.UtcNow,
            MetricValue<int>.Measured(10, "Ollama", "tokens", "qwen3:0.6b"),
            MetricValue<int>.Measured(20, "Ollama", "tokens", "qwen3:0.6b"),
            MetricValue<double>.Derived(100.0, "Ollama", "tok/s", "qwen3:0.6b"),
            MetricValue<double>.Estimated(110.0, "Proxy", "tok/s", "qwen3:0.6b", "window"),
            MetricValue<double>.Derived(500.0, "Ollama", "tok/s", "qwen3:0.6b"),
            MetricValue<double>.Measured(45.0, "Proxy", "ms", "qwen3:0.6b"),
            MetricValue<double>.Measured(45.0, "Proxy", "ms", "qwen3:0.6b"),
            MetricValue<double>.Measured(10.0, "Ollama", "ms", "qwen3:0.6b"),
            MetricValue<double>.Measured(250.0, "Ollama", "ms", "qwen3:0.6b"),
            null);

        string csv = ExportService.ExportHistoryToCsv([entry]);
        string json = ExportService.ExportHistoryToJson([entry]);

        Assert.Contains("qwen3:0.6b", csv);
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
    public void ModelSpecificBpeTokenizer_AppliesMergesAndSpecialTokens()
    {
        var tokens = new[] { "h", "e", "l", "o", "he", "ll", "llo", "hello", "<|im_end|>" };
        var merges = new[] { "h e", "l l", "he llo", "l o" };
        var tok = new ModelSpecificBpeTokenizer("test-bpe", tokens, merges);

        Assert.True(tok.IsModelSpecific);
        int c1 = tok.EstimateTokenCount("hello<|im_end|>");
        Assert.True(c1 >= 2);
    }

    [Theory]
    [InlineData("http://0.0.0.0:11435")]
    [InlineData("http://192.168.1.50:11435")]
    [InlineData("https://127.0.0.1:11435")]
    public async Task OllamaInferenceProxy_RefusesNonLoopbackOrHttpsListenUrl(string badUrl)
    {
        await using var proxy = new OllamaInferenceProxy();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            proxy.StartAsync(badUrl, "http://127.0.0.1:11434"));
    }

    [Fact]
    public async Task OllamaInferenceProxy_StreamsTracksAndEnforcesSecurityControls()
    {
        int upstreamPort = GetFreePort();
        int proxyPort = GetFreePort();

        using var upstreamListener = new HttpListener();
        upstreamListener.Prefixes.Add($"http://127.0.0.1:{upstreamPort}/");
        upstreamListener.Start();

        var upstreamCts = new CancellationTokenSource();
        Task upstreamLoop = Task.Run(async () =>
        {
            while (!upstreamCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await upstreamListener.GetContextAsync().WaitAsync(upstreamCts.Token);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    using var sr = new StreamReader(ctx.Request.InputStream);
                    string reqBody = await sr.ReadToEndAsync();
                    if (reqBody.Contains("mock-slow"))
                    {
                        ctx.Response.ContentType = "application/x-ndjson";
                        byte[] first = Encoding.UTF8.GetBytes("{\"model\":\"mock-slow\",\"response\":\"start \",\"done\":false}\n");
                        await ctx.Response.OutputStream.WriteAsync(first);
                        await ctx.Response.OutputStream.FlushAsync();
                        for (int k = 0; k < 20; k++)
                        {
                            await Task.Delay(50);
                            byte[] chunk = Encoding.UTF8.GetBytes("{\"model\":\"mock-slow\",\"response\":\"tick \",\"done\":false}\n");
                            try
                            {
                                await ctx.Response.OutputStream.WriteAsync(chunk);
                                await ctx.Response.OutputStream.FlushAsync();
                            }
                            catch
                            {
                                break;
                            }
                        }
                        try { ctx.Response.Abort(); } catch { }
                        return;
                    }

                    ctx.Response.ContentType = "application/x-ndjson";
                    byte[] c1 = Encoding.UTF8.GetBytes("{\"model\":\"mock-model\",\"thinking\":\"Let me think...\",\"done\":false}\n");
                    await ctx.Response.OutputStream.WriteAsync(c1);
                    await ctx.Response.OutputStream.FlushAsync();
                    await Task.Delay(40);

                    byte[] c2 = Encoding.UTF8.GetBytes("{\"model\":\"mock-model\",\"response\":\"Hello world! \",\"done\":false}\n");
                    await ctx.Response.OutputStream.WriteAsync(c2);
                    await ctx.Response.OutputStream.FlushAsync();
                    await Task.Delay(40);

                    byte[] c3 = Encoding.UTF8.GetBytes("{\"model\":\"mock-model\",\"response\":\"Done.\",\"done\":true,\"prompt_eval_count\":15,\"prompt_eval_duration\":15000000,\"eval_count\":20,\"eval_duration\":200000000,\"load_duration\":5000000,\"total_duration\":250000000}\n");
                    await ctx.Response.OutputStream.WriteAsync(c3);
                    await ctx.Response.OutputStream.FlushAsync();
                    ctx.Response.Close();
                });
            }
        });

        await using var proxy = new OllamaInferenceProxy();
        var completedTcs = new TaskCompletionSource<InferenceHistoryEntry>();
        proxy.InferenceCompleted += (_, entry) => completedTcs.TrySetResult(entry);

        await proxy.StartAsync($"http://127.0.0.1:{proxyPort}", $"http://127.0.0.1:{upstreamPort}");

        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });

        // 1. Streaming + thinking/visible separation + official metrics
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{proxyPort}/api/generate")
        {
            Content = JsonContent.Create(new { model = "mock-model", prompt = "SECRET_PROMPT_DO_NOT_STORE", stream = true })
        };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer SECRET_API_KEY_123");

        using HttpResponseMessage resp = await client.SendAsync(req);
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
        Assert.InRange(historyEntry.AverageTokensPerSec.Value, 99.0, 101.0);
        Assert.True(historyEntry.TimeToFirstVisibleAnswerMs.Value > historyEntry.TtftMs.Value);

        string exported = ExportService.ExportHistoryToJson(proxy.History);
        Assert.DoesNotContain("SECRET_PROMPT_DO_NOT_STORE", exported);
        Assert.DoesNotContain("SECRET_API_KEY_123", exported);

        // 2. Security: reject cross-origin CORS request
        using var corsReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{proxyPort}/api/version");
        corsReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example.com");
        using HttpResponseMessage corsResp = await client.SendAsync(corsReq);
        Assert.Equal(HttpStatusCode.Forbidden, corsResp.StatusCode);

        // 3. Security: reject invalid Host header (DNS rebinding)
        using var hostReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{proxyPort}/api/version");
        hostReq.Headers.Host = "evil.example.com:11435";
        using HttpResponseMessage hostResp = await client.SendAsync(hostReq);
        Assert.Equal(HttpStatusCode.Forbidden, hostResp.StatusCode);

        // 4. Cancellation pass-through
        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using var slowReq = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{proxyPort}/api/generate")
            {
                Content = JsonContent.Create(new { model = "mock-slow", prompt = "slow", stream = true })
            };
            using HttpResponseMessage slowResp = await client.SendAsync(slowReq, HttpCompletionOption.ResponseHeadersRead, cancelCts.Token);
            using Stream s = await slowResp.Content.ReadAsStreamAsync(cancelCts.Token);
            byte[] buf = new byte[1024];
            while (await s.ReadAsync(buf, cancelCts.Token) > 0) { }
        });

        bool recorded = false;
        for (int i = 0; i < 30; i++)
        {
            if (proxy.History.Any(h => h.FinalState is InferenceExecutionState.Cancelled or InferenceExecutionState.Failed))
            {
                recorded = true;
                break;
            }
            await Task.Delay(100);
        }
        Assert.True(recorded, $"Expected Cancelled/Failed in history. Count={proxy.History.Count}, Active={proxy.ActiveRequests.Count}");

        await proxy.StopAsync();
        upstreamCts.Cancel();
        upstreamListener.Stop();
        await upstreamLoop;
    }

    [Theory]
    [InlineData("/api/generate", true)]
    [InlineData("/api/generate", false)]
    [InlineData("/api/chat", true)]
    [InlineData("/api/chat", false)]
    public async Task OllamaNativeProxy_RequiresDoneAndIncludesTokenizerSetup(string endpoint, bool done)
    {
        int upstreamPort = GetFreePort();
        using var upstream = new HttpListener();
        upstream.Prefixes.Add($"http://127.0.0.1:{upstreamPort}/");
        upstream.Start();
        int proxyPort = GetFreePort();
        Task serve = Task.Run(async () =>
        {
            HttpListenerContext ctx = await upstream.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(ctx.Request.InputStream);
            await reader.ReadToEndAsync();
            ctx.Response.ContentType = "application/x-ndjson";
            byte[] bytes = Encoding.UTF8.GetBytes(done
                ? "{\"response\":\"hello\",\"done\":false}\n{\"done\":true,\"eval_count\":1,\"eval_duration\":100000000}\n"
                : "{\"response\":\"hello\",\"done\":false}\n");
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });

        await using var proxy = new OllamaInferenceProxy(new DelayedTestEstimatorFactory());
        var completed = new TaskCompletionSource<InferenceHistoryEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.InferenceCompleted += (_, entry) => completed.TrySetResult(entry);
        await proxy.StartAsync($"http://127.0.0.1:{proxyPort}", $"http://127.0.0.1:{upstreamPort}");
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        using var response = await client.PostAsJsonAsync($"http://127.0.0.1:{proxyPort}{endpoint}",
            new { model = "mock", stream = true });
        response.EnsureSuccessStatusCode();
        Assert.Contains("hello", await response.Content.ReadAsStringAsync());
        var history = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(done ? InferenceExecutionState.Completed : InferenceExecutionState.Failed, history.FinalState);
        Assert.True(history.TtftMs.IsAvailable);
        Assert.True(history.TtftMs.Value >= 200, $"Tokenizer initialization excluded: {history.TtftMs.Value} ms");
        if (done)
        {
            Assert.Equal(1, history.OutputTokens.Value);
            Assert.Equal(MetricReliability.Measured, history.OutputTokens.Reliability);
        }
        else
        {
            Assert.Equal("Upstream ended without done:true.", history.ErrorMessage);
        }
        await serve;
    }

    private sealed class DelayedTestEstimatorFactory : ITokenEstimatorFactory
    {
        public async Task<ITokenEstimator> GetEstimatorAsync(string upstreamUrl, string modelName,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(250, cancellationToken);
            return new TestEstimator();
        }
    }

    private sealed class TestEstimator : ITokenEstimator
    {
        public bool IsModelSpecific => false;
        public string MethodDescription => "Test estimator only";
        public int EstimateTokenCount(string text) => text.Length;
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
