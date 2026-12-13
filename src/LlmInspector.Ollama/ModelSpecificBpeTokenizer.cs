using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LlmInspector.Ollama;

/// <summary>
/// Builds a model-specific GPT-2 Byte-Level BPE tokenizer from Ollama's `/api/show` (`verbose: true`)
/// `tokenizer.ggml.tokens` and `tokenizer.ggml.merges` metadata. Falls back to `cl100k_base` if unavailable.
/// </summary>
public sealed partial class ModelSpecificBpeTokenizer : ITokenEstimator
{
    private static readonly char[] ByteToUnicode = BuildByteToUnicodeTable();

    private readonly Dictionary<(string, string), int> _mergeRanks;
    private readonly HashSet<string> _specialTokens;
    private readonly Regex? _specialTokenRegex;
    private readonly ConcurrentDictionary<string, int> _wordTokenCountCache = new(StringComparer.Ordinal);

    public string ModelName { get; }
    public bool IsModelSpecific => true;
    public string MethodDescription { get; }

    public ModelSpecificBpeTokenizer(
        string modelName,
        IReadOnlyList<string> tokens,
        IReadOnlyList<string> merges,
        IReadOnlyList<int>? tokenTypes = null)
    {
        ModelName = modelName;
        _mergeRanks = new Dictionary<(string, string), int>(merges.Count);
        for (int i = 0; i < merges.Count; i++)
        {
            string line = merges[i];
            int sp = line.IndexOf(' ');
            if (sp > 0 && sp < line.Length - 1)
            {
                string first = line[..sp];
                string second = line[(sp + 1)..];
                _mergeRanks.TryAdd((first, second), i);
            }
        }

        _specialTokens = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            // GGUF token_type 3 = control/special token, or common <|...|> / <think> patterns
            bool isSpecialType = tokenTypes is not null && i < tokenTypes.Count && tokenTypes[i] == 3;
            if (isSpecialType || (t.StartsWith("<|", StringComparison.Ordinal) && t.EndsWith("|>", StringComparison.Ordinal)))
            {
                if (t.Length >= 3)
                {
                    _specialTokens.Add(t);
                }
            }
        }

        if (_specialTokens.Count > 0)
        {
            string pattern = string.Join("|", _specialTokens
                .OrderByDescending(s => s.Length)
                .Take(64)
                .Select(Regex.Escape));
            _specialTokenRegex = new Regex(pattern, RegexOptions.Compiled);
        }

        MethodDescription = $"Model-specific GGUF BPE ({tokens.Count} vocab, {merges.Count} merges; finalized with Ollama eval_count)";
    }

    public int EstimateTokenCount(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        if (_specialTokenRegex is null)
        {
            return CountRegularTextTokens(text);
        }

        int total = 0;
        int lastIndex = 0;
        foreach (Match m in _specialTokenRegex.Matches(text))
        {
            if (m.Index > lastIndex)
            {
                total += CountRegularTextTokens(text[lastIndex..m.Index]);
            }
            total += 1;
            lastIndex = m.Index + m.Length;
        }

        if (lastIndex < text.Length)
        {
            total += CountRegularTextTokens(text[lastIndex..]);
        }

        return total;
    }

    private int CountRegularTextTokens(string text)
    {
        int total = 0;
        foreach (Match m in PreTokenizeRegex().Matches(text))
        {
            string chunk = m.Value;
            if (_wordTokenCountCache.TryGetValue(chunk, out int cached))
            {
                total += cached;
                continue;
            }

            string encoded = EncodeUtf8ToByteLevelUnicode(chunk);
            int count = ApplyBpe(encoded);
            if (_wordTokenCountCache.Count < 8192)
            {
                _wordTokenCountCache.TryAdd(chunk, count);
            }
            total += count;
        }
        return total;
    }

    private int ApplyBpe(string word)
    {
        if (word.Length <= 1)
        {
            return word.Length;
        }

        var symbols = new List<string>(word.Length);
        foreach (char c in word)
        {
            symbols.Add(c.ToString());
        }

        while (symbols.Count > 1)
        {
            int bestRank = int.MaxValue;
            int bestIndex = -1;

            for (int i = 0; i < symbols.Count - 1; i++)
            {
                if (_mergeRanks.TryGetValue((symbols[i], symbols[i + 1]), out int rank) && rank < bestRank)
                {
                    bestRank = rank;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0)
            {
                break;
            }

            string merged = symbols[bestIndex] + symbols[bestIndex + 1];
            symbols[bestIndex] = merged;
            symbols.RemoveAt(bestIndex + 1);
        }

        return symbols.Count;
    }

    private static string EncodeUtf8ToByteLevelUnicode(string input)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        var chars = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            chars[i] = ByteToUnicode[bytes[i]];
        }
        return new string(chars);
    }

    private static char[] BuildByteToUnicodeTable()
    {
        var bs = new List<int>(256);
        for (int b = '!'; b <= '~'; b++) bs.Add(b);
        for (int b = 0xA1; b <= 0xAC; b++) bs.Add(b);
        for (int b = 0xAE; b <= 0xFF; b++) bs.Add(b);

        var cs = new List<int>(bs);
        int n = 0;
        for (int b = 0; b < 256; b++)
        {
            if (!bs.Contains(b))
            {
                bs.Add(b);
                cs.Add(256 + n);
                n++;
            }
        }

        var map = new char[256];
        for (int i = 0; i < bs.Count; i++)
        {
            map[bs[i]] = (char)cs[i];
        }
        return map;
    }

    // GPT-2 / Qwen2-style pre-tokenization pattern
    [GeneratedRegex(@"'(?i:[sdmt]|ll|ve|re)| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+")]
    private static partial Regex PreTokenizeRegex();
}

public sealed class ModelSpecificTokenizerFactory : ITokenEstimatorFactory, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly BpeTokenEstimator _fallback = new();
    private readonly ConcurrentDictionary<string, ITokenEstimator> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    public ModelSpecificTokenizerFactory(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    public async Task<ITokenEstimator> GetEstimatorAsync(string upstreamUrl, string modelName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelName) || modelName == "unknown")
        {
            return _fallback;
        }

        if (_cache.TryGetValue(modelName, out ITokenEstimator? cached))
        {
            return cached;
        }

        await _fetchLock.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(modelName, out cached))
            {
                return cached;
            }

            ITokenEstimator? loaded = await TryLoadFromOllamaAsync(upstreamUrl, modelName, cancellationToken);
            ITokenEstimator chosen = loaded ?? _fallback;

            // Cap cache to 2 models to keep RAM footprint bounded
            if (_cache.Count >= 2)
            {
                _cache.Clear();
            }
            _cache[modelName] = chosen;
            return chosen;
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    private async Task<ITokenEstimator?> TryLoadFromOllamaAsync(string upstreamUrl, string modelName, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await _httpClient.PostAsJsonAsync(
                $"{upstreamUrl.TrimEnd('/')}/api/show",
                new { name = modelName, verbose = true },
                ct);

            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("model_info", out JsonElement mi) || mi.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!mi.TryGetProperty("tokenizer.ggml.tokens", out JsonElement tokensEl) || tokensEl.ValueKind != JsonValueKind.Array ||
                !mi.TryGetProperty("tokenizer.ggml.merges", out JsonElement mergesEl) || mergesEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            int mergeCount = mergesEl.GetArrayLength();
            if (mergeCount == 0)
            {
                return null;
            }

            var tokens = new List<string>(tokensEl.GetArrayLength());
            foreach (JsonElement t in tokensEl.EnumerateArray())
            {
                tokens.Add(t.GetString() ?? "");
            }

            var merges = new List<string>(mergeCount);
            foreach (JsonElement m in mergesEl.EnumerateArray())
            {
                string? s = m.GetString();
                if (!string.IsNullOrEmpty(s))
                {
                    merges.Add(s);
                }
            }

            List<int>? tokenTypes = null;
            if (mi.TryGetProperty("tokenizer.ggml.token_type", out JsonElement ttEl) && ttEl.ValueKind == JsonValueKind.Array)
            {
                tokenTypes = new List<int>(ttEl.GetArrayLength());
                foreach (JsonElement tt in ttEl.EnumerateArray())
                {
                    tokenTypes.Add(tt.TryGetInt32(out int v) ? v : 0);
                }
            }

            return new ModelSpecificBpeTokenizer(modelName, tokens, merges, tokenTypes);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _fetchLock.Dispose();
    }
}
