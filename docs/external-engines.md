# Experimental external engine monitoring

The Overview page has an opt-in **External engines** panel. It polls configured local HTTP endpoints in parallel, no more often than every three seconds. Enable the checkbox; enter a distinct root URL for each running server. Blank disables that adapter. Configuration is session-only. Monitoring is paused with the main monitor and stops on application shutdown. Requests are GET-only; no server, model, or inference is started automatically.

| Adapter | Endpoint | Metrics |
| --- | --- | --- |
| llama.cpp server | `/v1/models`, `/metrics` (`--metrics`) | Advertised models, server average generation and prompt throughput, processing/deferred requests, cumulative generated tokens, KV occupancy when available |
| LM Studio | `/api/v1/models` (fallback `/api/v0/models` on 404/405) | Loaded model instances, configured context length, quantization, KV offload setting when available |
| Strata | `/v1/models`, `/metrics?format=prometheus` | Advertised models, live generation and prefill throughput, last request decode throughput, running requests, KV occupancy, RAM and context limit when available |

These are separate from Ollama's existing inference history and proxy. Overview provides observational comparison and a shared live plot for Ollama and Strata; the sample scopes differ. Server averages and live generation are not interchangeable. An advertised model is not proof of model residency. LM Studio's model list does not expose live throughput. A KV GPU setting is not a measured number of bytes. Per-model CPU/GPU placement and per-request TTFT are unavailable for these external adapters. No automatic comparison benchmark is implemented here. llama.cpp router mode requiring a model query is not supported. Old Strata releases without the Prometheus endpoint may show unavailable. Only unlabelled single Prometheus samples are accepted; duplicate and labelled series are deliberately not aggregated. A successful generic `/v1/models` response does not establish engine identity.

Security: HTTP loopback root URLs only (localhost pinned to IPv4 loopback, IPv6 loopback also supported), no redirects, cookies or system HTTP proxy. Responses are limited to 4 MiB and each request has a two-second timeout. The monitor reads model/metric metadata only, does not save response bodies, and does not log bearer tokens. For servers requiring authentication, optionally set the appropriate environment variable in the launching process: `LLM_INSPECTOR_LLAMACPP_TOKEN`, `LLM_INSPECTOR_LMSTUDIO_TOKEN`, `LLM_INSPECTOR_STRATA_TOKEN`. Only configure ports you trust; any service listening at that port receives the corresponding token. Do not include credentials in the URL. No changes to external server configuration are made.

References:
- https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md
- https://lmstudio.ai/docs/developer/rest/list
- https://lmstudio.ai/docs/developer/rest/endpoints
- https://github.com/Niko1221/Strata/blob/main/docs/DETAILS.md

Initial implementation: parser and fake-HTTP tests supplied; live engine and Windows UI validation remain required.
