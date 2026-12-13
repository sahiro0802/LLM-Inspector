# Known Limitations (v0.1.0-alpha.1)

1. **CPU Temperature on Windows 11 (Non-Admin)**:
   - Without administrator privileges or a kernel-mode ring-0 driver, Windows `MSAcpi_ThermalZoneTemperature` and `Thermal Zone Information` counters are unsupported on most desktop motherboards (e.g., AMD Ryzen systems). LLM Inspector intentionally reports CPU Temperature as `Unavailable` rather than requiring elevation or bundling unsigned kernel drivers.
2. **Per-Process GPU VRAM under WDDM**:
   - On Windows Display Driver Model (WDDM), NVIDIA NVML frequently returns `NVML_VALUE_NOT_AVAILABLE` for per-process `usedGpuMemory`. LLM Inspector supplements this using Windows `GPU Process Memory` (`Dedicated Usage`) and `GPU Engine` performance counters, while clearly marking the source.
3. **Layer Offload & KV Cache Attribution with Multiple Loaded Models**:
   - Ollama's `/api/ps` does not expose per-model GPU layer counts or KV cache sizes directly. When multiple models are loaded simultaneously, `server.log` entries cannot always be unambiguously attributed to a specific model, so LLM Inspector marks those fields `Unavailable` instead of guessing.
4. **Live tok/s & TTFT in Read-Only Mode**:
   - Ollama does not provide a read-only telemetry stream for external clients' active generations. Live tok/s, TTFT, and active token counts require enabling the opt-in local proxy and pointing the client to the proxy URL.
5. **Streaming Tokenization Approximation**:
   - Intermediate `Estimated` token counts use `cl100k_base` BPE, which can differ slightly from model-specific tokenizers (e.g., Qwen, Llama 3) until finalized by Ollama's official `eval_count`.
6. **Platform Support**:
   - `v0.1.0-alpha.1` targets Windows 11 x64 and NVIDIA GPUs. Linux, macOS, AMD, and Intel GPU backends are planned for future releases.
