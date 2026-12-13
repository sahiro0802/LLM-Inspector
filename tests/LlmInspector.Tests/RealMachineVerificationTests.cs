using System.Diagnostics;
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
    public async Task Verify_Phase1_Hardware_And_Phase2_3_Ollama_RealMachine()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // --- Phase 1: Hardware Sampling ---
        using var cpu = new WindowsCpuMonitor();
        using var mem = new WindowsMemoryMonitor();
        using var wddm = new WindowsWddmGpuProcessProvider();
        using IGpuMonitor gpu = new NvidiaNvmlGpuMonitor(wddm);
        using var coordinator = new HardwareMonitorCoordinator(cpu, [gpu], mem);

        // Warmup sample for CPU delta
        _ = await coordinator.SampleOnceAsync();
        await Task.Delay(500);
        HardwareSnapshot hw = await coordinator.SampleOnceAsync();

        _output.WriteLine($"[HW] CPU: {hw.Cpu.Name.Value} | Cores: {hw.Cpu.PhysicalCores}P/{hw.Cpu.LogicalProcessors}L | Util: {hw.Cpu.TotalUtilizationPercent.Format()} ({hw.Cpu.TotalUtilizationPercent.Reliability}) | Clock: {hw.Cpu.ClockMHz.Format("F0")} ({hw.Cpu.ClockMHz.Reliability}) | Temp: {hw.Cpu.TemperatureCelsius.Format()} ({hw.Cpu.TemperatureCelsius.Reliability})");
        Assert.True(hw.Cpu.TotalUtilizationPercent.IsAvailable);
        Assert.Equal(MetricReliability.Unavailable, hw.Cpu.TemperatureCelsius.Reliability); // Verified non-admin Windows 11 constraint

        _output.WriteLine($"[HW] RAM: Used {hw.Memory.UsedBytes.Value / 1e9:F2} GB / Total {hw.Memory.TotalBytes.Value / 1e9:F2} GB | Ollama WS: {hw.Memory.OllamaProcessesWorkingSetBytes.Value / 1e6:F1} MB");
        Assert.True(hw.Memory.TotalBytes.Value > 0);

        Assert.NotEmpty(hw.Gpus);
        GpuSnapshot g0 = hw.Gpus[0];
        _output.WriteLine($"[HW] GPU0: {g0.Name.Value} | Util: {g0.GpuUtilizationPercent.Format("F0")} | VRAM: {g0.VramUsedBytes.Value / 1e6:F0} / {g0.VramTotalBytes.Value / 1e6:F0} MB | MemCtrl: {g0.MemoryControllerUtilizationPercent.Format("F0")} | Temp: {g0.TemperatureCelsius.Format("F1")} | Power: {g0.PowerDrawWatts.Format("F1")}/{g0.PowerLimitWatts.Format("F0")} | Clocks: {g0.GraphicsClockMHz.Format("F0")}/{g0.MemoryClockMHz.Format("F0")} | PCIe: Gen{g0.PcieLinkGen.Value} x{g0.PcieLinkWidth.Value} TX:{g0.PcieTxKBps.Format("F0")} RX:{g0.PcieRxKBps.Format("F0")} | Fan: {g0.FanSpeedPercent.Format("F0")}");
        Assert.Contains("RTX 3060", g0.Name.Value ?? "");

        // --- Condition 1: Unreachable Ollama (simulates stopped without killing user's Ollama) ---
        var discovery = new OllamaDiscoveryService(WindowsTcpListenerInspector.FindOllamaListeningUrls);
        using var ollama = new OllamaMonitorService(discovery, new OllamaLogParser());
        ollama.CustomEndpointUrl = "http://127.0.0.1:19999";
        OllamaSnapshot disconnected = await ollama.PollOnceAsync();
        _output.WriteLine($"[Cond 1 - Stopped/Unreachable] State={disconnected.ConnectionState}, Error={disconnected.LastError}");
        Assert.Equal(OllamaConnectionState.Disconnected, disconnected.ConnectionState);

        // --- Condition 2 & 10: Reconnect to real Ollama ---
        ollama.CustomEndpointUrl = null;
        OllamaSnapshot connected = await ollama.PollOnceAsync();
        _output.WriteLine($"[Cond 2/10 - Connected] State={connected.ConnectionState}, Endpoint={connected.EndpointUrl}, Source={connected.DiscoverySource}, Version={connected.Version.Value}, Installed={connected.InstalledModels.Count}");
        Assert.True(connected.ConnectionState is OllamaConnectionState.ConnectedIdle or OllamaConnectionState.ConnectedLoaded);
        Assert.NotNull(connected.EndpointUrl);

        // --- Start Opt-In Proxy ---
        int proxyPort = 11439;
        string proxyUrl = $"http://127.0.0.1:{proxyPort}";
        await using var proxy = new OllamaInferenceProxy();
        proxy.OnContextUsageObserved = ollama.RecordObservedContextUsage;
        await proxy.StartAsync(proxyUrl, connected.EndpointUrl!);

        using var bench = new InternalBenchmarkClient();

        bool sawActiveStreaming = false;
        proxy.ActiveInferenceUpdated += (_, snap) =>
        {
            if (snap.State == InferenceExecutionState.Generating)
            {
                sawActiveStreaming = true;
            }
        };

        // --- Condition 3, 4, 6, 7: GPU Full Placement (pick smallest runnable model < 10 GB) ---
        string? gpuModel = null;
        BenchmarkRunResult? gpuRun = null;
        foreach (InstalledModelInfo candidate in connected.InstalledModels
            .Where(m => m.SizeBytes < 10L * 1024 * 1024 * 1024)
            .OrderBy(m => m.SizeBytes))
        {
            BenchmarkRunResult attempt = await bench.RunGenerateAsync(proxyUrl, candidate.Name, "Count from 1 to 10 in one line.", numPredict: 64);
            if (attempt.Success)
            {
                gpuModel = candidate.Name;
                gpuRun = attempt;
                break;
            }
            _output.WriteLine($"[Skip model] {candidate.Name}: {attempt.Error}");
        }

        Assert.NotNull(gpuModel);
        Assert.NotNull(gpuRun);
        OllamaSnapshot afterGpuLoad = await ollama.PollOnceAsync();
        LoadedModelPlacement? gpuPlacement = afterGpuLoad.LoadedModels.FirstOrDefault(m => m.ModelName == gpuModel);
        Assert.NotNull(gpuPlacement);
        _output.WriteLine($"[Cond 3/4/6/7 - GPU Full] Model={gpuPlacement.ModelName} | Size={gpuPlacement.ModelSizeBytes.Value / 1e6:F1}MB | VRAM={gpuPlacement.GpuMemoryBytes.Value / 1e6:F1}MB | Ratio={gpuPlacement.VramPlacementPercent.Value:F1}% | Layers={gpuPlacement.GpuOffloadedLayers.Value}/{gpuPlacement.TotalLayers.Value} | KV={gpuPlacement.KvCacheBytes.Value / 1e6:F1}MB | Eval={gpuRun.EvalTokPerSec:F1} tok/s | SawStreaming={sawActiveStreaming}");

        // --- Condition 8: Inference Cancellation ---
        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        BenchmarkRunResult cancelRun = await bench.RunGenerateAsync(proxyUrl, gpuModel, "Write a very detailed 2000-word essay about operating system kernels, virtual memory, and compilers.", numPredict: 1000, cancellationToken: cancelCts.Token);
        await Task.Delay(150);
        _output.WriteLine($"[Cond 8 - Cancel] Success={cancelRun.Success}, Error={cancelRun.Error}, HistoryHasCancelled={proxy.History.Any(h => h.FinalState == InferenceExecutionState.Cancelled)}");
        Assert.False(cancelRun.Success);

        // --- Condition 9: Concurrent Parallel Requests ---
        Task<BenchmarkRunResult> p1 = bench.RunGenerateAsync(proxyUrl, gpuModel, "Say hello in Japanese.", numPredict: 32);
        Task<BenchmarkRunResult> p2 = bench.RunGenerateAsync(proxyUrl, gpuModel, "Say hello in French.", numPredict: 32);
        BenchmarkRunResult[] pResults = await Task.WhenAll(p1, p2);
        _output.WriteLine($"[Cond 9 - Parallel] R1={pResults[0].Success} ({pResults[0].EvalTokPerSec:F1} tok/s), R2={pResults[1].Success} ({pResults[1].EvalTokPerSec:F1} tok/s)");
        Assert.True(pResults[0].Success && pResults[1].Success);

        // --- Condition 5: Hybrid CPU+GPU Split Model (qwen3.8:27b-q4_K_M if installed) ---
        InstalledModelInfo? splitCandidate = connected.InstalledModels.FirstOrDefault(m => m.SizeBytes > 13L * 1024 * 1024 * 1024);
        if (splitCandidate is not null)
        {
            BenchmarkRunResult splitRun = await bench.RunGenerateAsync(proxyUrl, splitCandidate.Name, "Hi", numPredict: 8);
            OllamaSnapshot afterSplit = await ollama.PollOnceAsync();
            LoadedModelPlacement? splitPlacement = afterSplit.LoadedModels.FirstOrDefault(m => m.ModelName == splitCandidate.Name);
            if (splitPlacement is not null)
            {
                _output.WriteLine($"[Cond 5 - Split CPU+GPU] Model={splitPlacement.ModelName} | Size={splitPlacement.ModelSizeBytes.Value / 1e9:F2}GB | VRAM={splitPlacement.GpuMemoryBytes.Value / 1e9:F2}GB | CPU_Est={splitPlacement.CpuEstimatedMemoryBytes.Value / 1e9:F2}GB | VRAM%={splitPlacement.VramPlacementPercent.Value:F1}% | Layers={splitPlacement.GpuOffloadedLayers.Value}/{splitPlacement.TotalLayers.Value} | Eval={splitRun.EvalTokPerSec:F1} tok/s");
                Assert.True(splitPlacement.VramPlacementPercent.Value < 99.0);
                Assert.True(splitPlacement.CpuEstimatedMemoryBytes.Value > 0);
            }
        }
        else
        {
            _output.WriteLine("[Cond 5 - Split CPU+GPU] Unverified: no model > 13GB installed.");
        }

        // --- Condition 12: Performance Comparison (Without vs With Monitoring) ---
        // Reload gpuModel and warmup once
        _ = await bench.RunGenerateAsync(connected.EndpointUrl!, gpuModel, "Warmup", numPredict: 16);
        const string benchPrompt = "List 5 key design principles of low-overhead system monitoring tools in concise bullet points.";

        // Without monitoring (coordinator stopped, direct Ollama API)
        coordinator.Stop();
        var withoutScores = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            BenchmarkRunResult r = await bench.RunGenerateAsync(connected.EndpointUrl!, gpuModel, benchPrompt, numPredict: 128, temperature: 0.0, seed: 42);
            if (r.Success && r.EvalTokPerSec.HasValue) withoutScores.Add(r.EvalTokPerSec.Value);
        }

        // With monitoring (coordinator 1000ms + proxy)
        coordinator.SamplingInterval = TimeSpan.FromMilliseconds(1000);
        coordinator.Start();
        var withScores = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            BenchmarkRunResult r = await bench.RunGenerateAsync(proxyUrl, gpuModel, benchPrompt, numPredict: 128, temperature: 0.0, seed: 42);
            if (r.Success && r.EvalTokPerSec.HasValue) withScores.Add(r.EvalTokPerSec.Value);
        }

        double avgWithout = withoutScores.Average();
        double stdWithout = StdDev(withoutScores);
        double avgWith = withScores.Average();
        double stdWith = StdDev(withScores);
        double diffPct = (avgWith - avgWithout) / avgWithout * 100.0;

        _output.WriteLine($"[Cond 12 - Perf Comparison ({gpuModel}, n=5)] Without: {avgWithout:F2} ± {stdWithout:F2} tok/s | With: {avgWith:F2} ± {stdWith:F2} tok/s | Delta: {diffPct:+0.00;-0.00}%");

        // --- Condition 11: Continuous Monitoring Footprint (30 seconds at 1000ms) ---
        var cpuSamples = new List<double>();
        var ramSamplesMb = new List<double>();
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(1000);
            HardwareSnapshot? s = coordinator.LatestSnapshot;
            if (s is not null)
            {
                if (s.AppCpuPercent.IsAvailable) cpuSamples.Add(s.AppCpuPercent.Value);
                ramSamplesMb.Add(s.AppWorkingSetBytes.Value / (1024.0 * 1024.0));
            }
        }

        _output.WriteLine($"[Cond 11 - 30s Continuous Monitoring] App CPU avg={cpuSamples.DefaultIfEmpty(0).Average():F3}% max={cpuSamples.DefaultIfEmpty(0).Max():F3}% | App RAM avg={ramSamplesMb.DefaultIfEmpty(0).Average():F1} MB max={ramSamplesMb.DefaultIfEmpty(0).Max():F1} MB");

        await proxy.StopAsync();
    }

    private static double StdDev(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return 0;
        double avg = values.Average();
        double sumSq = values.Sum(v => (v - avg) * (v - avg));
        return Math.Sqrt(sumSq / (values.Count - 1));
    }
}
