using LlmInspector.Core.Services;

namespace LlmInspector.Core.Localization;

public sealed class LocalizationService
{
    private AppLanguage _language = AppLanguage.Japanese;

    public event EventHandler? LanguageChanged;

    public AppLanguage CurrentLanguage
    {
        get => _language;
        set
        {
            if (_language != value)
            {
                _language = value;
                LanguageChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        var dict = _language == AppLanguage.Japanese ? Ja : En;
        return dict.TryGetValue(key, out string? value) ? value : key;
    }

    private static readonly Dictionary<string, string> Ja = new()
    {
        ["App.Title"] = "LLM Inspector",
        ["Nav.Overview"] = "概要 (Overview)",
        ["Nav.Inference"] = "推論 (Inference)",
        ["Nav.ModelPlacement"] = "モデル配置 (Placement)",
        ["Nav.Hardware"] = "ハードウェア (Hardware)",
        ["Nav.History"] = "履歴 (History)",
        ["Nav.Settings"] = "設定 (Settings)",
        ["Status.Monitoring"] = "監視中",
        ["Status.Paused"] = "停止中",
        ["Status.OllamaConnected"] = "Ollama 接続中",
        ["Status.OllamaDisconnected"] = "Ollama 未接続",
        ["Status.ProxyActive"] = "詳細計測プロキシ稼働中",
        ["Status.ProxyInactive"] = "通常監視モード (読取専用)",
        ["Common.Unavailable"] = "Unavailable",
        ["Common.Start"] = "監視開始",
        ["Common.Stop"] = "監視停止",
        ["Common.ExportCsv"] = "CSV エクスポート",
        ["Common.ExportJson"] = "JSON エクスポート",
        ["Common.Clear"] = "クリア",
        ["Common.Refresh"] = "更新",
        ["Overview.CpuUsage"] = "CPU 使用率",
        ["Overview.GpuUsage"] = "GPU 使用率",
        ["Overview.VramUsage"] = "VRAM 使用量",
        ["Overview.RamUsage"] = "RAM 使用量",
        ["Overview.GenSpeed"] = "生成速度 (tok/s)",
        ["Overview.LoadedModels"] = "ロード中のモデル",
        ["Overview.RealtimeComparison"] = "CPU / GPU 使用率 & 生成速度 (時系列)",
        ["Inference.Title"] = "推論パフォーマンス監視",
        ["Inference.ModeNotice"] = "通常監視モードでは読み取り専用APIのみ使用します。リアルタイムtok/s・TTFT計測には「設定」または下のスイッチから詳細計測プロキシを有効化してください。",
        ["Inference.EnableProxy"] = "詳細計測プロキシを有効化 (localhost)",
        ["Inference.TestClient"] = "内部テストクライアント (プロキシ経由)",
        ["Inference.RunTest"] = "テスト推論を実行",
        ["Inference.CancelTest"] = "キャンセル",
        ["Placement.Title"] = "モデル配置 & オフロード詳細",
        ["Placement.Note"] = "注意: /api/ps の size / size_vram、ログ由来のレイヤーオフロード率、実際のGPU演算負荷は異なる指標です。",
        ["Hardware.Title"] = "ハードウェア詳細監視",
        ["Hardware.CpuSection"] = "CPU",
        ["Hardware.GpuSection"] = "GPU",
        ["Hardware.RamSection"] = "メモリ (RAM)",
        ["Hardware.ProcessesSection"] = "プロセス別リソース使用状況",
        ["History.Title"] = "推論履歴 & エクスポート",
        ["Settings.Title"] = "アプリケーション設定",
        ["Settings.Interval"] = "監視間隔",
        ["Settings.Theme"] = "テーマ",
        ["Settings.Language"] = "言語",
        ["Settings.OllamaEndpoint"] = "Ollama カスタムエンドポイント (空欄で自動検出)",
        ["Settings.ProxyUrl"] = "詳細計測プロキシ リッスンURL",
        ["Settings.SanitizeExport"] = "エクスポート時にユーザー名・パス・IPをマスクする"
    };

    private static readonly Dictionary<string, string> En = new()
    {
        ["App.Title"] = "LLM Inspector",
        ["Nav.Overview"] = "Overview",
        ["Nav.Inference"] = "Inference",
        ["Nav.ModelPlacement"] = "Model Placement",
        ["Nav.Hardware"] = "Hardware",
        ["Nav.History"] = "History",
        ["Nav.Settings"] = "Settings",
        ["Status.Monitoring"] = "Monitoring",
        ["Status.Paused"] = "Paused",
        ["Status.OllamaConnected"] = "Ollama Connected",
        ["Status.OllamaDisconnected"] = "Ollama Disconnected",
        ["Status.ProxyActive"] = "Detailed Proxy Active",
        ["Status.ProxyInactive"] = "Read-Only Monitor Mode",
        ["Common.Unavailable"] = "Unavailable",
        ["Common.Start"] = "Start",
        ["Common.Stop"] = "Stop",
        ["Common.ExportCsv"] = "Export CSV",
        ["Common.ExportJson"] = "Export JSON",
        ["Common.Clear"] = "Clear",
        ["Common.Refresh"] = "Refresh",
        ["Overview.CpuUsage"] = "CPU Utilization",
        ["Overview.GpuUsage"] = "GPU Utilization",
        ["Overview.VramUsage"] = "VRAM Usage",
        ["Overview.RamUsage"] = "RAM Usage",
        ["Overview.GenSpeed"] = "Generation Speed (tok/s)",
        ["Overview.LoadedModels"] = "Loaded Models",
        ["Overview.RealtimeComparison"] = "CPU / GPU Utilization & Generation Speed (Time Series)",
        ["Inference.Title"] = "Inference Performance Monitor",
        ["Inference.ModeNotice"] = "Read-only monitor mode never alters Ollama or clients. Enable the local opt-in proxy below or in Settings to measure live tok/s and TTFT.",
        ["Inference.EnableProxy"] = "Enable Detailed Proxy Mode (localhost)",
        ["Inference.TestClient"] = "Internal Benchmark Client (via Proxy)",
        ["Inference.RunTest"] = "Run Test Inference",
        ["Inference.CancelTest"] = "Cancel",
        ["Placement.Title"] = "Model Placement & Offload Details",
        ["Placement.Note"] = "Note: /api/ps size/size_vram, log-derived layer offload ratio, and live GPU compute utilization are distinct metrics.",
        ["Hardware.Title"] = "Hardware Monitor",
        ["Hardware.CpuSection"] = "CPU",
        ["Hardware.GpuSection"] = "GPU",
        ["Hardware.RamSection"] = "Memory (RAM)",
        ["Hardware.ProcessesSection"] = "Process Resource Usage",
        ["History.Title"] = "Inference History & Export",
        ["Settings.Title"] = "Settings",
        ["Settings.Interval"] = "Sampling Interval",
        ["Settings.Theme"] = "Theme",
        ["Settings.Language"] = "Language",
        ["Settings.OllamaEndpoint"] = "Custom Ollama Endpoint (blank = auto-discover)",
        ["Settings.ProxyUrl"] = "Detailed Proxy Listen URL",
        ["Settings.SanitizeExport"] = "Sanitize usernames, paths, and private IPs on export"
    };
}
