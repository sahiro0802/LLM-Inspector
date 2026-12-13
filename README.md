# LLM Inspector

[![Build and Unit Tests](https://github.com/your-org/LLM-Inspector/actions/workflows/ci.yml/badge.svg)](https://github.com/your-org/LLM-Inspector/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> **v0.1.0-alpha.1** — A dedicated, read-only-by-default real-time task manager for local LLM inference (Ollama), hardware telemetry, and CPU/GPU offload inspection.

[日本語版 README はこちら (README.ja.md)](README.ja.md)

![Overview](docs/screenshots/01-overview.png)

## Purpose

LLM Inspector is **not** another chat UI. It is a standalone diagnostic and resource-monitoring tool designed to run alongside your existing Ollama clients (CLI, WebUI, IDE extensions, or custom apps) with minimal overhead.

## Key Features (v0.1.0-alpha.1)

- **Windows 11 Task-Manager-Style UI**: High-density, flat layout with Dark/Light themes, Japanese/English UI switching, left navigation (`Overview`, `Inference`, `Model Placement`, `Hardware`, `History`, `Settings`), and real-time time-series charts.
- **Phase 1 — Hardware Monitoring**:
  - **CPU**: Model name, overall & per-core utilization, derived clock, non-admin thermal probe (`Unavailable` when restricted by Windows 11), top & Ollama-related process CPU/RAM usage.
  - **GPU (NVIDIA NVML + Windows WDDM)**: Multi-GPU support, GPU compute utilization, VRAM used/total, memory controller utilization, temperature, power draw/limit, graphics/memory clocks, PCIe TX/RX throughput, PCIe link gen/width, fan speed, and per-process GPU usage (supplemented via Windows `GPU Process Memory` / `GPU Engine` counters under WDDM).
  - **RAM**: Total, used, available, and Ollama-related process working set / private memory.
  - **Sampling Intervals**: 250ms, 500ms, 1000ms (default), 2000ms.
- **Phase 2 — Ollama Integration (Read-Only)**:
  - Auto-discovery via custom endpoint, `OLLAMA_HOST`, active `ollama` TCP listeners, and `127.0.0.1:11434`.
  - Strict separation of `/api/ps` `size` & `size_vram`, derived CPU memory estimate, `server.log` layer offload ratio, KV cache size, context slot configuration, and GPU compute utilization.
  - Safe log tailing with rotation and stale-entry detection.
- **Phase 3 — Inference Performance Monitoring**:
  - **Read-Only Default Mode**: Zero changes to Ollama or existing clients.
  - **Detailed Proxy Mode (Opt-In `127.0.0.1:11435`)**: Streaming NDJSON/SSE pass-through, live `tok/s` (via `cl100k_base` BPE during streaming, finalized with Ollama's official `eval_count`/`eval_duration`), TTFT, Time to First Visible Answer (separating `thinking` chunks), parallel request IDs, cancellation/error pass-through, and a built-in test client.
- **Data Reliability & Privacy**:
  - Every metric carries `[M] Measured`, `[D] Derived`, `[E] Estimated`, `[U] Unavailable`, or `[S] Stale` plus source, unit, target, and timestamp.
  - Zero telemetry, no cloud/account/API key required, no prompt/response persistence, and automatic sanitization on CSV/JSON export.

## Building from Source

```powershell
dotnet build LlmInspector.slnx -c Release
dotnet test LlmInspector.slnx -c Release --filter "Category!=RealMachine"
```

## Documentation

- [Architecture](docs/architecture.md)
- [Metrics & Methodology](docs/metrics-and-methodology.md)
- [Known Limitations](docs/known-limitations.md)
- [Third-Party Notices](THIRD_PARTY_NOTICES.md)
- [Security Policy](SECURITY.md)
- [Contributing](CONTRIBUTING.md)
