using System.Text;

namespace LlmInspector.Ollama;

/// <summary>Request-local, rate-limited estimate. Never retains an unbounded transcript.</summary>
public sealed class BoundedLiveTokenCounter(ITokenEstimator estimator)
{
    public const int MaxTextChars = 16_384;
    public const double SampleIntervalMs = 200;
    private readonly StringBuilder _text = new();
    private double _lastSampleMs = double.NegativeInfinity;
    private bool _dirty;
    public bool IsUnavailable { get; private set; }
    public int? LastCount { get; private set; }

    public void Append(string? text)
    {
        if (IsUnavailable || string.IsNullOrEmpty(text)) return;
        if (text.Length > MaxTextChars - _text.Length)
        {
            Disable();
            return;
        }
        _text.Append(text);
        _dirty = true;
    }

    public bool TrySample(double elapsedMs, bool force = false)
    {
        if (IsUnavailable || !_dirty || (!force && elapsedMs - _lastSampleMs < SampleIntervalMs)) return false;
        try
        {
            int count = estimator.EstimateTokenCount(_text.ToString());
            if (count < 0) { Disable(); return false; }
            LastCount = count;
            _lastSampleMs = elapsedMs;
            _dirty = false;
            return true;
        }
        catch
        {
            // Estimation failure must not affect forwarding.
            Disable();
            return false;
        }
    }

    public void Disable()
    {
        IsUnavailable = true;
        LastCount = null;
        _text.Clear();
        _text.Capacity = 16;
        _dirty = false;
    }
}
