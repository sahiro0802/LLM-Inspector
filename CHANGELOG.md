# Changelog

All notable changes to this project will be documented in this file.

## [v0.2.0-alpha.1] - Preview candidate

### Added and changed
- Shared 120-second time axis; distinct live, server-average and completed-request throughput semantics.
- Experimental local adapters for llama.cpp, LM Studio and Strata; host-level heuristic load hints.
- Incremental GUI collection updates and bounded, throttled token estimation; no cross-request generated-fragment cache.
- More robust inference completion and proxy shutdown handling; proxy-observed streaming response timing includes tokenizer setup.
- Updated Tmds.DBus.Protocol to 0.21.3 to address the previously reported advisory.
- Portable benchmark runs can use isolated settings.

### Validation and limitations
- 51 non-real-machine tests passed on the development PC before candidate packaging changes. Re-run tests on the candidate.
- Live external-engine integration, sustained GUI resource use, and controlled cross-engine benchmarking are not yet validated. See known limitations.

## [v0.1.0-alpha.2] - 2026-12-14

### Changed & Improved
- **Local Proxy Migration & Hardening**: Replaced `Microsoft.AspNetCore.App` (Kestrel) with BCL `System.Net.HttpListener`, reducing portable ZIP size from 59.8 MB to 47.2 MB. Enforced strict `127.0.0.1`/`localhost`-only binding, `Host` header validation (DNS rebinding protection), `Origin` header validation (CORS protection), 32 MB body cap, and 32-request concurrency limit.
- **Model-Specific BPE Tokenization**: Added `ModelSpecificBpeTokenizer` using Ollama `/api/show` (`verbose: true`) `tokenizer.ggml.tokens` and `tokenizer.ggml.merges` with lazy `cl100k_base` fallback.
- **Performance Optimization**: Eliminated per-second full process enumeration in `WindowsMemoryMonitor` and added 3-second caching for per-process CPU and WDDM GPU counters.
- **UI Polish**: Fixed KPI text truncation on Overview and button clipping on Inference; unified Japanese/English localization across all views; rendered `Unavailable` chart points as gaps (`NaN`) rather than `0`.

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
