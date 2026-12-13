# Changelog

All notable changes to this project will be documented in this file.

## [v0.1.0-alpha.1] - 2026-12-14

### Added
- **Phase 1 (Hardware Monitoring)**:
  - Windows CPU monitor (name, overall/per-core utilization, derived clock, non-admin thermal probe with `Unavailable` fallback, per-process CPU usage).
  - NVIDIA NVML GPU monitor (multi-GPU support, utilization, VRAM used/total, memory controller utilization, temperature, power draw/limit, graphics/memory clocks, PCIe TX/RX throughput, link gen/width, fan speed, per-process GPU usage with Windows WDDM `GPU Process Memory` / `GPU Engine` supplementation).
  - Windows RAM monitor (total, used, available, Ollama-related process working set and private bytes).
  - Configurable sampling intervals: 250ms, 500ms, 1000ms (default), 2000ms.
- **Phase 2 (Ollama Integration)**:
  - Auto-discovery via custom endpoint, `OLLAMA_HOST`, active process TCP listener (`GetExtendedTcpTable`), and `127.0.0.1:11434`.
  - Read-only monitoring of `/api/version`, `/api/ps`, `/api/tags`, `/api/show`, and `server.log` (layer offload, KV cache size, `n_ctx_slot`, rotation & stale detection).
  - Strict separation of `/api/ps` `size` / `size_vram`, derived CPU memory estimate, layer offload ratio, and GPU compute utilization.
- **Phase 3 (Inference Performance)**:
  - Read-only default mode + opt-in localhost proxy (`127.0.0.1:11435`) for streaming NDJSON/SSE telemetry.
  - Real-time tok/s, average/peak tok/s, prompt eval tok/s, input/output tokens, TTFT, time to first visible answer (separating `thinking` chunks), load duration, total duration, parallel request tracking, cancellation/error pass-through.
  - BPE token estimation (`cl100k_base`) during streaming; official Ollama `eval_count` / `eval_duration` prioritized on completion.
  - Built-in test/benchmark client.
- **UI & Data Reliability**:
  - Windows 11 Task-Manager-inspired Avalonia UI with 6 views (`Overview`, `Inference`, `Model Placement`, `Hardware`, `History`, `Settings`), Dark/Light themes, Japanese/English UI, and non-color-dependent reliability tags (`[M]`, `[D]`, `[E]`, `[U]`, `[S]`).
  - CSV/JSON export with automatic privacy sanitization.
