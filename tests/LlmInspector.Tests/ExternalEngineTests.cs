using System.Net;
using LlmInspector.Core.Engines;
using LlmInspector.Core.Metrics;
using Xunit;

namespace LlmInspector.Tests;

public sealed class ExternalEngineTests
{
    [Fact]
    public void Endpoint_OnlyAcceptsLocalRootHttp()
    {
        Assert.Equal("http://127.0.0.1:1234/", ExternalEngineMonitor.NormalizeEndpoint("http://localhost:1234")?.AbsoluteUri);
        Assert.NotNull(ExternalEngineMonitor.NormalizeEndpoint("http://[::1]:8080"));
        foreach (var url in new[] { "https://localhost:1234", "http://example.com", "http://localhost.evil.com", "http://127.0.0.1:1234/v1", "http://user:secret@localhost:1234", "http://localhost:1234/?x=y" })
            Assert.Null(ExternalEngineMonitor.NormalizeEndpoint(url));
    }

    [Fact]
    public void LlamaMetrics_AveragesNotLiveAndMissingNotZero()
    {
        var s = ExternalEngineMonitor.ParsePrometheus(ExternalEngineKind.LlamaCpp, "{\"data\":[{\"id\":\"a\"}]}", "llamacpp:predicted_tokens_seconds 12.5\nllamacpp:requests_processing 0\nllamacpp:kv_cache_usage_ratio 0.5\n");
        Assert.Single(s.Models);
        Assert.Equal(12.5, s.Metrics[0].Value);
        Assert.Contains("not live", s.Metrics[0].Note!);
        Assert.Equal(MetricReliability.Unavailable, s.Metrics[1].Reliability);
        Assert.Equal(MetricReliability.Measured, s.Metrics[2].Reliability);
        Assert.Equal(0d, s.Metrics[2].Value);
        Assert.Equal(50d, s.Metrics[4].Value);
        Assert.Equal(MetricReliability.Derived, s.Metrics[4].Reliability);
    }

    [Fact]
    public void StrataMetrics_RejectsDuplicateAndInvalidSamples()
    {
        var s = ExternalEngineMonitor.ParsePrometheus(ExternalEngineKind.Strata, null, "strata:live_tok_s 17.2\nvllm:num_requests_running 1\nvllm:num_requests_running 2\nvllm:kv_cache_usage_perc NaN\nstrata:ram_used_bytes 1048576\n");
        Assert.Equal(17.2, s.Metrics[0].Value);
        Assert.Equal(MetricReliability.Unavailable, s.Metrics[1].Reliability);
        Assert.Equal(MetricReliability.Unavailable, s.Metrics[2].Reliability);
        Assert.Equal(1d, s.Metrics[3].Value);
    }

    [Fact]
    public void LabelledSeriesAreNotSilentlyCombined()
    {
        var s = ExternalEngineMonitor.ParsePrometheus(ExternalEngineKind.Strata, null, "strata:live_tok_s{model=\"a\"} 20\nstrata:live_tok_s{model=\"b\"} 30\n");
        Assert.Equal(MetricReliability.Unavailable, s.Metrics[0].Reliability);
    }

    [Fact]
    public void LmStudio_LoadedInstancesAndContextOnly()
    {
        var s = ExternalEngineMonitor.ParseLmStudio("""{"models":[{"key":"a","quantization":{"name":"Q4"},"loaded_instances":[{"id":"a-loaded","config":{"context_length":4096,"offload_kv_cache_to_gpu":true}}]},{"key":"b","loaded_instances":[]}]}""", false);
        Assert.Equal("a-loaded", Assert.Single(s.Models));
        Assert.Equal(1d, s.Metrics[0].Value);
        Assert.Equal(4096d, s.Metrics[1].Value);
        Assert.Equal(MetricReliability.Unavailable, s.Metrics[2].Reliability);
        Assert.Contains(s.Details, x => x.Contains("configuration, not bytes"));
    }

    [Fact]
    public void LmStudio_MissingInstanceListIsNotIdle()
    {
        var s = ExternalEngineMonitor.ParseLmStudio("""{"models":[{"key":"a"}]}""", false);
        Assert.Equal(MetricReliability.Unavailable, s.Metrics[0].Reliability);
    }

    [Fact]
    public async Task LmStudio_FallbackUsesOnlyGetAndHonors404()
    {
        using var handler = new FakeHandler();
        using var monitor = new ExternalEngineMonitor(handler);
        var s = await monitor.PollAsync(ExternalEngineKind.LmStudio, "http://localhost:1234");
        Assert.Equal(new[] { "/api/v1/models", "/api/v0/models" }, handler.Paths);
        Assert.Equal("legacy", Assert.Single(s.Models));
        Assert.Equal(1d, s.Metrics[0].Value);
    }

    [Fact]
    public async Task InvalidEndpointDoesNotSendRequest()
    {
        using var handler = new FakeHandler();
        using var monitor = new ExternalEngineMonitor(handler);
        var s = await monitor.PollAsync(ExternalEngineKind.LmStudio, "http://example.org");
        Assert.Empty(handler.Paths);
        Assert.Empty(s.Metrics);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(request.RequestUri.AbsolutePath == "/api/v1/models"
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"legacy","state":"loaded"}]}""") });
        }
    }
}
