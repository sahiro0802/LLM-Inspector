# Metrics & Methodology

## Data Reliability Classification

Every metric exposed by LLM Inspector carries a `MetricReliability` classification, source string, UTC timestamp, unit, and target:

- **`Measured` (`[M]`)**: Directly read from OS APIs, Windows Performance Counters, NVML, or official Ollama API responses.
- **`Derived` (`[D]`)**: Deterministically computed from measured values (e.g., `VRAM % = size_vram / size * 100`, `Average tok/s = eval_count / eval_duration`).
- **`Estimated` (`[E]`)**: Approximated via heuristics, `cl100k_base` BPE tokenization during streaming, or `server.log` parsing.
- **`Unavailable` (`[U]`)**: Cannot be queried on the current OS, driver, or privilege level. Never fabricated.
- **`Stale` (`[S]`)**: Previously obtained data whose source has stopped updating or exceeded freshness thresholds.

## Distinguishing Placement vs. Offload vs. Compute Load

LLM Inspector explicitly separates three commonly confused metrics:

1. **VRAM Byte Placement (`/api/ps` `size` and `size_vram`)**: Total model footprint vs. bytes resident in GPU VRAM. `CPU Estimated Memory` is derived as `max(0, size - size_vram)`.
2. **Layer Offload Ratio (`server.log` `load_tensors: offloaded X/Y layers to GPU`)**: Parsed from Ollama's `llama.cpp` backend log. Not guaranteed to equal byte placement % because embedding/output/KV buffers vary in size.
3. **GPU Compute Utilization (`NVML nvmlDeviceGetUtilizationRates`)**: Instantaneous SM/core activity percentage during the past sample period.

## Tokenization & Streaming Speed

- Stream chunk counts are **never** treated as token counts.
- While a response is streaming through the opt-in proxy, `ModelSpecificTokenizerFactory` attempts to load the model's own GGUF BPE vocabulary and merge table via `/api/show` (`verbose: true`), falling back to lazy `Microsoft.ML.Tokenizers` (`cl100k_base`) only when BPE merges are unavailable.
- When Ollama emits `"done": true`, official `prompt_eval_count`, `eval_count`, `prompt_eval_duration`, `eval_duration`, `load_duration`, and `total_duration` replace intermediate estimates as `Measured` / `Derived`.
- **TTFT** measures time to the first token chunk (`thinking` or visible); **Time to First Visible Answer** excludes `thinking`-only chunks until non-whitespace `response` / `content` arrives.
