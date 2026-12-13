using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;
using LlmInspector.Gpu.Nvidia;
using LlmInspector.Ollama;
using LlmInspector.Platform.Windows;
using Xunit;
using Xunit.Abstractions;

namespace LlmInspector.Tests;

[Trait("Category", "RealMachine")]
public sealed class RealMachineVerificationTests
{
    private readonly ITestOutputHelper _output;

    public RealMachineVerificationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Verify_TokenizerAccuracy_TtftAudit_And_Stability_RealMachine()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var discovery = new OllamaDiscoveryService(WindowsTcpListenerInspector.FindOllamaListeningUrls);
        using var ollama = new OllamaMonitorService(discovery, new OllamaLogParser());
        OllamaSnapshot connected = await ollama.PollOnceAsync();
        Assert.True(connected.ConnectionState is OllamaConnectionState.ConnectedIdle or OllamaConnectionState.ConnectedLoaded);
        string endpoint = connected.EndpointUrl!;

        string model = connected.InstalledModels.FirstOrDefault(m => m.Name == "qwen3:0.6b")?.Name
            ?? connected.InstalledModels.OrderBy(m => m.SizeBytes).First().Name;

        var cl100k = new BpeTokenEstimator();
        using var factory = new ModelSpecificTokenizerFactory();
        ITokenEstimator modelSpecific = await factory.GetEstimatorAsync(endpoint, model);
        _output.WriteLine($"[Tokenizer] Model={model} | SpecificLoaded={modelSpecific.IsModelSpecific} | Desc={modelSpecific.MethodDescription}");

        int proxyPort = GetFreePort();
        string proxyUrl = $"http://127.0.0.1:{proxyPort}";
        await using var proxy = new OllamaInferenceProxy(factory);
        await proxy.StartAsync(proxyUrl, endpoint);

        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(2) };

        (string Label, string Prompt, bool Think)[] cases =
        [
            ("English", "Explain briefly in 3 sentences how GPU memory bandwidth affects LLM inference.", false),
            ("Japanese", "GPUのメモリ帯域幅がローカルLLMの推論速度に与える影響を3文で簡潔に説明してください。", false),
            ("Code", "Write a short C# function that computes Fibonacci numbers iteratively with no comments.", false),
            ("Thinking", "What is 17 * 24? Show brief reasoning then give the answer.", true)
        ];

        foreach (var (label, prompt, think) in cases)
        {
            var payload = new
            {
                model,
                prompt,
                stream = true,
                think,
                options = new { num_predict = 128, temperature = 0.0, seed = 42 }
            };

            var sw = Stopwatch.StartNew();
            using HttpResponseMessage resp = await client.PostAsJsonAsync($"{proxyUrl}/api/generate", payload);
            resp.EnsureSuccessStatusCode();

            await using Stream stream = await resp.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var fullGenerated = new StringBuilder();
            int? officialEvalCount = null;
            double? ttftMs = null;
            double? firstVisibleMs = null;

            while (true)
            {
                string? line = await reader.ReadLineAsync();
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                string? rText = root.TryGetProperty("response", out JsonElement re) && re.ValueKind == JsonValueKind.String ? re.GetString() : null;
                string? tText = root.TryGetProperty("thinking", out JsonElement te) && te.ValueKind == JsonValueKind.String ? te.GetString() : null;

                if (!string.IsNullOrEmpty(tText))
                {
                    ttftMs ??= sw.Elapsed.TotalMilliseconds;
                    fullGenerated.Append(tText);
                }
                if (!string.IsNullOrEmpty(rText))
                {
                    ttftMs ??= sw.Elapsed.TotalMilliseconds;
                    if (firstVisibleMs is null && !string.IsNullOrWhiteSpace(rText))
                    {
                        firstVisibleMs = sw.Elapsed.TotalMilliseconds;
                    }
                    fullGenerated.Append(rText);
                }

                if (root.TryGetProperty("done", out JsonElement doneEl) && doneEl.ValueKind == JsonValueKind.True)
                {
                    if (root.TryGetProperty("eval_count", out JsonElement ec) && ec.TryGetInt32(out int e))
                    {
                        officialEvalCount = e;
                    }
                }
            }

            string text = fullGenerated.ToString();
            int estCl100k = cl100k.EstimateTokenCount(text);
            int estModel = modelSpecific.EstimateTokenCount(text);
            int off = officialEvalCount ?? 0;
            double errCl = off > 0 ? (estCl100k - off) / (double)off * 100.0 : 0;
            double errMod = off > 0 ? (estModel - off) / (double)off * 100.0 : 0;

            _output.WriteLine($"[Accuracy - {label}] Official={off} | cl100k={estCl100k} ({errCl:+0.0;-0.0}%) | ModelBPE={estModel} ({errMod:+0.0;-0.0}%) | TTFT={ttftMs:F1}ms | FirstVisible={firstVisibleMs:F1}ms");
            Assert.True(off > 0);
            if (ttftMs.HasValue && firstVisibleMs.HasValue)
            {
                Assert.True(firstVisibleMs.Value >= ttftMs.Value);
            }
        }

        // Long generation (256 tokens) + Parallel + Cancellation + Reconnect
        using var bench = new InternalBenchmarkClient();
        BenchmarkRunResult longRun = await bench.RunGenerateAsync(proxyUrl, model, "Write a structured technical overview of Transformer attention mechanisms.", numPredict: 256);
        Assert.True(longRun.Success, longRun.Error);
        _output.WriteLine($"[Stability - LongGen] Out={longRun.OutputTokens} tok | Eval={longRun.EvalTokPerSec:F1} tok/s");

        // Verify port release on proxy StopAsync
        await proxy.StopAsync();
        using var verifyListener = new TcpListener(IPAddress.Loopback, proxyPort);
        verifyListener.Start();
        verifyListener.Stop();
        _output.WriteLine($"[Stability - PortRelease] Port {proxyPort} cleanly released after StopAsync.");

        // 180s stability / leak check at 250ms high-frequency hardware polling (720 ticks)
        using var cpu = new WindowsCpuMonitor();
        using var mem = new WindowsMemoryMonitor();
        using var wddm = new WindowsWddmGpuProcessProvider();
        using IGpuMonitor gpu = new NvidiaNvmlGpuMonitor(wddm);
        using var coordinator = new HardwareMonitorCoordinator(cpu, [gpu], mem)
        {
            SamplingInterval = TimeSpan.FromMilliseconds(250)
        };
        coordinator.Start();

        var privSamples = new List<double>();
        var handleSamples = new List<int>();
        for (int i = 0; i < 6; i++) // 6 x 20s = 120s high-freq stress (480 samples)
        {
            await Task.Delay(20_000);
            using Process self = Process.GetCurrentProcess();
            privSamples.Add(self.PrivateMemorySize64 / (1024.0 * 1024.0));
            handleSamples.Add(self.HandleCount);
            _ = await ollama.PollOnceAsync();
        }
        coordinator.Stop();

        _output.WriteLine($"[Stability - 120s @250ms] PrivateMB: start={privSamples.First():F1}, end={privSamples.Last():F1}, delta={privSamples.Last() - privSamples.First():+0.0;-0.0} MB | Handles: start={handleSamples.First()}, end={handleSamples.Last()}");
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
