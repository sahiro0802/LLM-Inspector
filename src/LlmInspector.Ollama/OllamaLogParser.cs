using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LlmInspector.Ollama;

public sealed record ParsedModelLoadLog(
    DateTimeOffset? TimestampUtc,
    int? GpuOffloadedLayers,
    int? TotalLayers,
    long? KvCacheBytes,
    int? ContextSlotSize,
    string SourceLine);

public sealed partial class OllamaLogParser
{
    private readonly string _logDirectory;
    private long _lastLength;
    private string? _lastLogPath;

    public OllamaLogParser(string? logDirectory = null)
    {
        _logDirectory = logDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Ollama");
    }

    public ParsedModelLoadLog? ReadLatestLoadInfo(DateTimeOffset? expectedAfterUtc = null)
    {
        string logPath = Path.Combine(_logDirectory, "server.log");
        if (!File.Exists(logPath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(logPath);
            // Detect log rotation
            if (_lastLogPath != logPath || info.Length < _lastLength)
            {
                _lastLength = info.Length;
                _lastLogPath = logPath;
            }
            else
            {
                _lastLength = info.Length;
            }

            // Read only the tail (max 512 KB) to keep memory and CPU minimal
            const int maxTailBytes = 512 * 1024;
            string tailText;
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long startPos = Math.Max(0, fs.Length - maxTailBytes);
                fs.Seek(startPos, SeekOrigin.Begin);
                using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                tailText = reader.ReadToEnd();
            }

            string[] lines = tailText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            DateTimeOffset? currentTimestamp = null;

            int? offloaded = null;
            int? totalLayers = null;
            long kvCacheBytes = 0;
            bool sawKv = false;
            int? ctxSlot = null;
            DateTimeOffset? loadTimestamp = null;

            // Scan from oldest to newest within tail so the latest load block wins
            foreach (string line in lines)
            {
                Match tsMatch = TimestampRegex().Match(line);
                if (tsMatch.Success && DateTimeOffset.TryParse(tsMatch.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsedTs))
                {
                    currentTimestamp = parsedTs.ToUniversalTime();
                }

                // New model load resets previous block accumulators
                if (line.Contains("loading model tensors", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("llama_model_load_from_file", StringComparison.OrdinalIgnoreCase))
                {
                    offloaded = null;
                    totalLayers = null;
                    kvCacheBytes = 0;
                    sawKv = false;
                    ctxSlot = null;
                    loadTimestamp = currentTimestamp;
                }

                Match offloadMatch = OffloadRegex().Match(line);
                if (offloadMatch.Success &&
                    int.TryParse(offloadMatch.Groups[1].Value, out int off) &&
                    int.TryParse(offloadMatch.Groups[2].Value, out int tot))
                {
                    offloaded = off;
                    totalLayers = tot;
                    loadTimestamp ??= currentTimestamp;
                }

                Match kvMatch = KvBufferRegex().Match(line);
                if (kvMatch.Success &&
                    double.TryParse(kvMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double mib))
                {
                    kvCacheBytes += (long)(mib * 1024.0 * 1024.0);
                    sawKv = true;
                    loadTimestamp ??= currentTimestamp;
                }

                Match ctxMatch = CtxSlotRegex().Match(line);
                if (ctxMatch.Success && int.TryParse(ctxMatch.Groups[1].Value, out int nCtx))
                {
                    ctxSlot = nCtx;
                    loadTimestamp ??= currentTimestamp;
                }
            }

            if (offloaded is null && !sawKv && ctxSlot is null)
            {
                return null;
            }

            if (expectedAfterUtc.HasValue && loadTimestamp.HasValue && loadTimestamp.Value < expectedAfterUtc.Value.AddMinutes(-30))
            {
                // Log entry is older than the active session threshold
                return new ParsedModelLoadLog(
                    loadTimestamp,
                    offloaded,
                    totalLayers,
                    sawKv ? kvCacheBytes : null,
                    ctxSlot,
                    "Stale server.log entry");
            }

            return new ParsedModelLoadLog(
                loadTimestamp ?? currentTimestamp,
                offloaded,
                totalLayers,
                sawKv ? kvCacheBytes : null,
                ctxSlot,
                "server.log");
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"time=(\S+)")]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"offloaded\s+(\d+)/(\d+)\s+layers\s+to\s+GPU", RegexOptions.IgnoreCase)]
    private static partial Regex OffloadRegex();

    [GeneratedRegex(@"KV\s+buffer\s+size\s*=\s*([0-9.]+)\s*MiB", RegexOptions.IgnoreCase)]
    private static partial Regex KvBufferRegex();

    [GeneratedRegex(@"n_ctx_slot\s*=\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex CtxSlotRegex();
}
