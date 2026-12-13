namespace LlmInspector.Ollama;

public sealed record DiscoveredEndpoint(string BaseUrl, string Source);

public sealed class OllamaDiscoveryService
{
    private readonly Func<IReadOnlyList<string>>? _processListenerProvider;
    private readonly Func<string, string?> _envReader;

    public OllamaDiscoveryService(
        Func<IReadOnlyList<string>>? processListenerProvider = null,
        Func<string, string?>? envReader = null)
    {
        _processListenerProvider = processListenerProvider;
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
    }

    public IReadOnlyList<DiscoveredEndpoint> GetCandidateEndpoints(string? customEndpointUrl = null)
    {
        var candidates = new List<DiscoveredEndpoint>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? raw, string source)
        {
            string? normalized = NormalizeBaseUrl(raw);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
            {
                candidates.Add(new DiscoveredEndpoint(normalized, source));
            }
        }

        if (!string.IsNullOrWhiteSpace(customEndpointUrl))
        {
            AddCandidate(customEndpointUrl, "Settings (Custom Endpoint)");
        }

        string? envHost = _envReader("OLLAMA_HOST");
        if (!string.IsNullOrWhiteSpace(envHost))
        {
            AddCandidate(envHost, "Environment (OLLAMA_HOST)");
        }

        if (_processListenerProvider is not null)
        {
            try
            {
                foreach (string url in _processListenerProvider())
                {
                    AddCandidate(url, "Process TCP Listener");
                }
            }
            catch
            {
                // Ignore listener inspection errors
            }
        }

        AddCandidate("http://127.0.0.1:11434", "Default Localhost");
        AddCandidate("http://localhost:11434", "Default Localhost");

        return candidates;
    }

    public static string? NormalizeBaseUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim().TrimEnd('/');

        if (trimmed.StartsWith(":", StringComparison.Ordinal))
        {
            trimmed = $"http://127.0.0.1{trimmed}";
        }
        else if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                 !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = $"http://{trimmed}";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        string host = uri.Host;
        if (host is "0.0.0.0" or "::" or "[::]")
        {
            host = "127.0.0.1";
        }

        int port = uri.IsDefaultPort ? 11434 : uri.Port;
        return $"{uri.Scheme}://{host}:{port}";
    }
}
