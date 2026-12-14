# Known Limitations (v0.2.0-alpha.1)

1. **CPU Temperature on Windows 11 (Non-Admin)**:
   - Without administrator privileges or a kernel-mode ring-0 driver, Windows `MSAcpi_ThermalZoneTemperature` and `Thermal Zone Information` counters are unsupported on most desktop motherboards (e.g., AMD Ryzen systems). LLM Inspector intentionally reports CPU Temperature as `Unavailable` rather than requiring elevation or bundling unsigned kernel drivers.
2. **Per-Process GPU VRAM under WDDM**:
   - On Windows Display Driver Model (WDDM), NVIDIA NVML frequently returns `NVML_VALUE_NOT_AVAILABLE` for per-process `usedGpuMemory`. LLM Inspector supplements this using Windows `GPU Process Memory` (`Dedicated Usage`) and `GPU Engine` performance counters, while clearly marking the source.
3. **Layer Offload & KV Cache Attribution with Multiple Loaded Models**:
   - Ollama's `/api/ps` does not expose per-model GPU layer counts or KV cache sizes directly. When multiple models are loaded simultaneously, `server.log` entries cannot always be unambiguously attributed to a specific model, so LLM Inspector marks those fields `Unavailable` instead of guessing.
4. **Live tok/s & TTFT in Read-Only Mode**:
   - Ollama does not provide a read-only telemetry stream for external clients' active generations. Live tok/s, TTFT, and active token counts require enabling the opt-in local proxy and pointing the client to the proxy URL.
5. **Streaming Tokenization Approximation**:
   - Intermediate `Estimated` token counts use model-specific BPE where available, with `cl100k_base` as a fallback. Both can differ from the official tokenizer; Ollama's final `eval_count` takes precedence.
6. **Platform Support**:
   - The preview targets Windows 11 x64 and NVIDIA GPUs. Linux, macOS, AMD, and Intel GPU backends are planned for future releases.

## Quality batch (after alpha.2)

- Live token estimation is throttled to a maximum of five regular samples per second, plus a final sample if official counts are missing. The per-request transcript used for estimation is capped at 16,384 UTF-16 code units. Above that limit or if estimation fails, live estimated counts and rates become unavailable; official completion counts and durations are still used. This deliberately trades some long-response coverage for bounded estimation cost. No cross-request cache stores generated text fragments. Managed-memory release is not guaranteed secure erasure.
- Model-specific BPE remains approximate: code, whitespace, non-BPE models and model-specific pre-tokenization can produce differences. Tokenizer metadata is cached by upstream URL and model name, not model digest; replacing a model at the same name can require restarting Inspector. Failed metadata lookups can be retried.
- OpenAI-compatible SSE completion requires `[DONE]`; non-streaming compact JSON uses a choice finish reason. Reported usage counts are accepted, but without native generation duration throughput is estimated or unavailable. Multiple choices are not estimated as one transcript. Non-streaming responses do not provide TTFT. This is not a claim of compatibility with every OpenAI-compatible server or arbitrary SSE framing.
- The benchmark waits 30 seconds before sampling and reports missing samples as JSON null rather than zero. Actual CPU/RAM and long-run stability improvements require Windows verification.

## Multi-engine observations and host load hints

- The Overview comparison is observational, not a controlled cross-engine benchmark. Ollama single-request proxy live estimates and Strata engine-wide live reports use a shared 120-second time axis and one tok/s scale, but their scopes differ. Strata live points require a known positive running-request count; server averages and last-request rates are displayed separately. Missing, failed or stale samples are not zero. LM Studio's model-list adapter does not provide throughput.
- Host-level diagnostic hints use up to 12 seconds of recent observations, at least three samples spanning six seconds, no gap above five seconds, and 80% valid samples and threshold agreement per rule. Thresholds: VRAM 95%, RAM 90%, CPU 80% with GPU at most 40%, GPU 90%. GPU-related hints are unavailable on hosts without exactly one monitored GPU. These are heuristic observations, not measured bottleneck attribution; other processes, memory bandwidth, thermal and scheduler behavior may matter. No tuning or inference is started automatically.
- Cross-engine controlled runs, matched model settings, process attribution, and energy-per-token comparisons remain unimplemented. Actual Windows GUI behavior and non-Ollama engine integration require real-machine verification.
