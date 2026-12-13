# Architecture

## Overview

LLM Inspector is structured into modular layers so that OS-specific and GPU-vendor-specific implementations remain strictly isolated behind platform-agnostic interfaces.

```
LlmInspector.App (Avalonia 11 + CommunityToolkit.Mvvm)
 ├── LlmInspector.Core (MetricValue<T>, Reliability, RingBuffer, Interfaces, Localization, PrivacySanitizer, Export)
 ├── LlmInspector.Platform.Windows (WindowsCpuMonitor, WindowsMemoryMonitor, WDDM GPU PerfCounters, TCP Listener Inspector)
 ├── LlmInspector.Gpu.Nvidia (NVML P/Invoke Wrapper, Multi-GPU Enumeration)
 └── LlmInspector.Ollama (Auto-Discovery, Read-Only API Monitor, server.log Parser, Opt-In Local Proxy, BPE Estimator)
```

## Portability Boundaries

- **OS Abstraction**: `ICpuMonitor`, `IMemoryMonitor`, `IGpuProcessSupplementalProvider`, and `IHardwareMonitorCoordinator` allow future `LlmInspector.Platform.Linux` and `LlmInspector.Platform.macOS` implementations without touching UI or Ollama layers.
- **GPU Vendor Abstraction**: `IGpuMonitor` allows future AMD (ROCm/ADL/sysfs) and Intel (Level Zero/IGCL) monitors alongside `LlmInspector.Gpu.Nvidia`.
- **Memory & Performance Bounds**: All time-series charts and history lists use fixed-capacity `RingBuffer<T>` instances. Performance counters are instantiated once and reused rather than spawning external CLI tools (`nvidia-smi`, `powershell`) per tick.

## Read-Only vs Opt-In Proxy Modes

1. **Read-Only Monitor Mode (Default)**: Polls Ollama's `/api/version`, `/api/ps`, `/api/tags`, `/api/show`, and tails `server.log`. Never alters Ollama configuration, never restarts Ollama, and never unloads models.
2. **Detailed Proxy Mode (Opt-In)**: Starts a local Kestrel HTTP reverse proxy on `127.0.0.1:11435` only when explicitly enabled by the user. Streams NDJSON/SSE chunks immediately while computing BPE token estimates in-flight and adopting official Ollama metrics on completion.
