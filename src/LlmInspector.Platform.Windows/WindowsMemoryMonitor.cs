using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LlmInspector.Core.Interfaces;
using LlmInspector.Core.Metrics;
using LlmInspector.Core.Models;

namespace LlmInspector.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsMemoryMonitor : IMemoryMonitor
{
    private bool _disposed;

    public Task<MemorySnapshot> SampleAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var memStatus = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };

        MetricValue<long> total;
        MetricValue<long> available;
        MetricValue<long> used;

        if (NativeMethods.GlobalMemoryStatusEx(ref memStatus))
        {
            long totalBytes = (long)memStatus.ullTotalPhys;
            long availBytes = (long)memStatus.ullAvailPhys;
            long usedBytes = Math.Max(0, totalBytes - availBytes);

            total = MetricValue<long>.Measured(totalBytes, "Win32 GlobalMemoryStatusEx", "B", "System RAM", now);
            available = MetricValue<long>.Measured(availBytes, "Win32 GlobalMemoryStatusEx", "B", "System RAM", now);
            used = MetricValue<long>.Derived(usedBytes, "TotalPhys - AvailPhys", "B", "System RAM", now);
        }
        else
        {
            total = MetricValue<long>.Unavailable("Win32 GlobalMemoryStatusEx", "B", "System RAM", "API failed", now);
            available = MetricValue<long>.Unavailable("Win32 GlobalMemoryStatusEx", "B", "System RAM", "API failed", now);
            used = MetricValue<long>.Unavailable("Win32 GlobalMemoryStatusEx", "B", "System RAM", "API failed", now);
        }

        long ollamaWorkingSet = 0;
        long ollamaPrivate = 0;
        int ollamaProcCount = 0;

        string[] ollamaProcNames = ["ollama", "ollama app", "ollama_llama_server"];
        foreach (string procName in ollamaProcNames)
        {
            foreach (Process proc in Process.GetProcessesByName(procName))
            {
                try
                {
                    ollamaWorkingSet += proc.WorkingSet64;
                    ollamaPrivate += proc.PrivateMemorySize64;
                    ollamaProcCount++;
                }
                catch
                {
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        var ollamaWsMetric = ollamaProcCount > 0
            ? MetricValue<long>.Measured(ollamaWorkingSet, "Process.WorkingSet64 (Ollama processes)", "B", "Ollama RAM", now)
            : MetricValue<long>.Measured(0, "Process.WorkingSet64 (No Ollama running)", "B", "Ollama RAM", now);

        var ollamaPrivMetric = ollamaProcCount > 0
            ? MetricValue<long>.Measured(ollamaPrivate, "Process.PrivateMemorySize64 (Ollama processes)", "B", "Ollama RAM", now)
            : MetricValue<long>.Measured(0, "Process.PrivateMemorySize64 (No Ollama running)", "B", "Ollama RAM", now);

        return Task.FromResult(new MemorySnapshot(
            now,
            total,
            used,
            available,
            ollamaWsMetric,
            ollamaPrivMetric));
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
