# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `v0.1.0-alpha.1` | Yes (best-effort alpha) |

## Security & Privacy Design

LLM Inspector is a 100% local, offline-capable desktop monitoring tool:

- **Zero Telemetry**: No analytics, crash reporting, or outbound network calls.
- **No Credentials Required**: Does not require accounts, API keys, or cloud services.
- **No Administrator Privileges Required**: Runs under standard user privileges. Sensors that require kernel/admin drivers are explicitly reported as `Unavailable`.
- **Read-Only Default Mode**: Does not modify Ollama configuration, restart Ollama, or unload models.
- **Opt-In Local Proxy**: The detailed inference proxy binds strictly to `127.0.0.1` by default, only starts when explicitly enabled by the user, and does not persist prompt text, assistant responses, or `Authorization` headers.
- **Sanitized Exports**: CSV and JSON diagnostic exports automatically redact local usernames, absolute filesystem paths, private/Tailscale IPs, and bearer/API tokens when sanitization is enabled (default: on).

## Reporting a Vulnerability

If you discover a security vulnerability, please do not open a public issue with exploit details. Instead, report it privately to the maintainers via GitHub Security Advisories (once published) or by contacting the repository owner directly.
