using System.Net;
using System.Net.Http.Json;
using System.Text;
using LlmInspector.Core.Models;
using LlmInspector.Core.Metrics;
using LlmInspector.Ollama;
using Xunit;

namespace LlmInspector.Tests;

public sealed class BatchQualityTests
{
    [Fact]
    public void LiveCounter_ThrottlesRepeatedFullTextCountingAndFlushesFinal()
    {
        var estimator = new CountingEstimator();
        var counter = new BoundedLiveTokenCounter(estimator);
        counter.Append("a");
        Assert.True(counter.TrySample(0));
        for (int i = 1; i < 200; i++)
        {
            counter.Append("b");
            Assert.False(counter.TrySample(i));
        }
        Assert.Equal(1, estimator.Calls);
        Assert.True(counter.TrySample(200));
        Assert.Equal(200, counter.LastCount);
        counter.Append("c");
        Assert.True(counter.TrySample(201, force: true));
        Assert.Equal(201, counter.LastCount);
        Assert.Equal(3, estimator.Calls);
    }

    [Fact]
    public void LiveCounter_DropsEstimateWhenTextLimitIsExceeded()
    {
        var counter = new BoundedLiveTokenCounter(new CountingEstimator());
        counter.Append(new string('a', BoundedLiveTokenCounter.MaxTextChars));
        Assert.True(counter.TrySample(0));
        counter.Append("b");
        Assert.True(counter.IsUnavailable);
        Assert.Null(counter.LastCount);
        Assert.False(counter.TrySample(500, force: true));
    }

    [Fact]
    public void LiveCounter_DisablesOnEstimatorFailure()
    {
        var counter = new BoundedLiveTokenCounter(new CountingEstimator { Throw = true });
        counter.Append("text");
        Assert.False(counter.TrySample(0));
        Assert.True(counter.IsUnavailable);
        Assert.Null(counter.LastCount);
    }

    [Fact]
    public void LiveCounter_DoesNotRecountUnchangedText()
    {
        var estimator = new CountingEstimator();
        var counter = new BoundedLiveTokenCounter(estimator);
        counter.Append("x");
        Assert.True(counter.TrySample(0));
        Assert.False(counter.TrySample(500));
        Assert.False(counter.TrySample(600, force: true));
        Assert.Equal(1, estimator.Calls);
    }

    [Theory]
    [InlineData("sse-complete", true)]
    [InlineData("sse-truncated", false)]
    [InlineData("sse-error", false)]
    [InlineData("json-complete", true)]
    public async Task OpenAiProxy_RequiresProtocolCompletionAndUsesReportedUsage(string scenario, bool complete)
    {
        using var upstream = new HttpListener();
        int upstreamPort = FreePort();
        upstream.Prefixes.Add($"http://127.0.0.1:{upstreamPort}/");
        upstream.Start();
        bool streaming = scenario != "json-complete";
        Task serve = Task.Run(async () =>
        {
            var ctx = await upstream.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(ctx.Request.InputStream);
            await reader.ReadToEndAsync();
            ctx.Response.ContentType = streaming ? "text/event-stream" : "application/json";
            string body = streaming
                ? "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"hello\"}}]}\n\n"
                    + (scenario == "sse-error" ? "data: {\"error\":{\"message\":\"mock error\"}}\n\n" : "")
                    + (scenario != "sse-truncated" ? "data: {\"choices\":[{\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":1}}\n\ndata: [DONE]\n\n" : "")
                : "{\"choices\":[{\"message\":{\"content\":\"hello\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":1}}";
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });
        int port = FreePort();
        await using var proxy = new OllamaInferenceProxy(new TestFactory());
        var completed = new TaskCompletionSource<InferenceHistoryEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.InferenceCompleted += (_, entry) => completed.TrySetResult(entry);
        await proxy.StartAsync($"http://127.0.0.1:{port}", $"http://127.0.0.1:{upstreamPort}");
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
        using var response = await client.PostAsJsonAsync($"http://127.0.0.1:{port}/v1/chat/completions", new { model = "mock", stream = streaming });
        response.EnsureSuccessStatusCode();
        Assert.Contains("hello", await response.Content.ReadAsStringAsync());
        var entry = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(complete ? InferenceExecutionState.Completed : InferenceExecutionState.Failed, entry.FinalState);
        if (complete)
        {
            Assert.Equal(1, entry.OutputTokens.Value);
            Assert.Equal(MetricReliability.Measured, entry.OutputTokens.Reliability);
        }
        Assert.Equal(streaming, entry.TtftMs.IsAvailable);
        await serve;
        await proxy.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(proxy.ActiveRequests);
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class TestFactory : ITokenEstimatorFactory
    {
        public Task<ITokenEstimator> GetEstimatorAsync(string upstreamUrl, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult<ITokenEstimator>(new CountingEstimator());
    }

    private sealed class CountingEstimator : ITokenEstimator
    {
        public int Calls { get; private set; }
        public bool Throw { get; init; }
        public string MethodDescription => "test";
        public bool IsModelSpecific => false;
        public int EstimateTokenCount(string text)
        {
            Calls++;
            if (Throw) throw new InvalidOperationException();
            return text.Length;
        }
    }
}
