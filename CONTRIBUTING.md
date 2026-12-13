# Contributing to LLM Inspector

Thank you for your interest in contributing to LLM Inspector!

## Development Prerequisites

- .NET 10 SDK (LTS)
- Windows 11 (x64) for `LlmInspector.Platform.Windows`
- NVIDIA Driver with `nvml.dll` (optional; gracefully reports `Unavailable` if absent)
- Ollama (optional for unit tests; required for real-machine integration tests)

## Building & Testing

```powershell
dotnet build LlmInspector.slnx -c Release
dotnet test LlmInspector.slnx -c Release --filter "Category!=RealMachine"
```

## Architecture Guidelines

- Keep OS-specific code in `LlmInspector.Platform.<OS>` behind `LlmInspector.Core.Interfaces`.
- Keep GPU vendor-specific code in `LlmInspector.Gpu.<Vendor>` behind `IGpuMonitor`.
- Never fabricate or extrapolate `Measured` values. Use `MetricReliability` (`Measured`, `Derived`, `Estimated`, `Unavailable`, `Stale`) accurately with provenance metadata.
- Never silently restart Ollama, alter its configuration, or unload user models.

## Pull Request Checklist

1. Ensure all unit/mock tests pass (`Category!=RealMachine`).
2. Do not commit personal paths, usernames, private IPs, or local logs.
3. Update documentation (`README.md`, `README.ja.md`, `docs/`) if adding new metrics or settings.
