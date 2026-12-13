using Microsoft.ML.Tokenizers;

namespace LlmInspector.Ollama;

public interface ITokenEstimator
{
    int EstimateTokenCount(string text);
    string MethodDescription { get; }
}

/// <summary>
/// Estimates token counts during streaming using cl100k_base BPE tokenizer.
/// Never treats SSE/NDJSON chunk count as token count.
/// </summary>
public sealed class BpeTokenEstimator : ITokenEstimator
{
    private readonly Tokenizer _tokenizer;

    public BpeTokenEstimator()
    {
        _tokenizer = TiktokenTokenizer.CreateForModel("gpt-4");
    }

    public string MethodDescription => "Microsoft.ML.Tokenizers (cl100k_base BPE approximation; finalized with Ollama eval_count on completion)";

    public int EstimateTokenCount(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        return _tokenizer.CountTokens(text);
    }
}
