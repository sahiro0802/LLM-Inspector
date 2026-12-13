using Microsoft.ML.Tokenizers;

namespace LlmInspector.Ollama;

public interface ITokenEstimator
{
    int EstimateTokenCount(string text);
    string MethodDescription { get; }
    bool IsModelSpecific { get; }
}

public interface ITokenEstimatorFactory
{
    Task<ITokenEstimator> GetEstimatorAsync(string upstreamUrl, string modelName, CancellationToken cancellationToken = default);
}

/// <summary>
/// Lazy-initialized cl100k_base BPE fallback estimator.
/// Consumes zero vocabulary memory when Detailed Proxy Mode is disabled.
/// </summary>
public sealed class BpeTokenEstimator : ITokenEstimator
{
    private readonly Lazy<Tokenizer> _tokenizer = new(() => TiktokenTokenizer.CreateForModel("gpt-4"));

    public bool IsModelSpecific => false;
    public string MethodDescription => "cl100k_base BPE fallback (finalized with Ollama eval_count on completion)";

    public int EstimateTokenCount(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        return _tokenizer.Value.CountTokens(text);
    }
}
