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
        ["Btn.StartPause"] = "開始 / 一時停止",
        ["Btn.Refresh"] = "更新",
        ["Btn.RunTest"] = "テスト実行",
        ["Btn.Cancel"] = "キャンセル",
        ["Btn.ExportCsv"] = "CSV 出力",
        ["Btn.ExportJson"] = "JSON 出力",
        ["Btn.Clear"] = "クリア",
        ["Overview.Title"] = "概要 (Overview)",
        ["Overview.ChartTitle"] = "過去120秒 | CPU % (青) / GPU % (緑) / 生成 tok/s (橙)",
        ["Overview.OllamaSection"] = "Ollama ランタイム & ロード済みモデル",
        ["Overview.NoModels"] = "現在ロードされているモデルはありません。",
        ["Inference.Title"] = "推論パフォーマンス監視",
        ["Inference.ModeNotice"] = "通常監視モードでは読み取り専用APIのみ使用します。リアルタイムtok/s・TTFT計測には「設定」または下のスイッチから詳細計測プロキシを有効化してください。",
        ["Inference.EnableProxy"] = "詳細計測プロキシを有効化 (127.0.0.1 のみ)",
        ["Inference.ChartTitle"] = "生成速度 (tok/s) | 過去120秒・監視間隔でサンプリング",
        ["Inference.ActiveTitle"] = "実行中の推論リクエスト",
        ["Inference.NoActive"] = "現在実行中の推論リクエストはありません。",
        ["Inference.TestClient"] = "内部テストクライアント (プロキシ有効時はプロキシ経由)",
        ["Placement.Title"] = "モデル配置 & オフロード詳細",
        ["Placement.Note"] = "注意: /api/ps の size / size_vram、ログ由来のレイヤーオフロード率、実際のGPU演算負荷は異なる指標です。",
        ["Placement.Empty"] = "ロード済みモデルがありません。Ollama でモデルを実行すると配置詳細が表示されます。",
        ["Hardware.Title"] = "ハードウェア詳細監視",
        ["Hardware.RamSection"] = "メモリ (RAM)",
        ["Hardware.ProcessesSection"] = "上位 CPU / Ollama プロセス",
        ["History.Title"] = "推論履歴 & エクスポート",
        ["History.Empty"] = "推論履歴はまだありません（詳細計測プロキシ経由の推論が完了すると記録されます）。",
        ["Settings.Title"] = "アプリケーション設定",
        ["Settings.Interval"] = "監視間隔 (ms)",
        ["Settings.DarkMode"] = "ダークモード",
        ["Settings.JapaneseUi"] = "日本語 UI (Japanese)",
        ["Settings.OllamaEndpoint"] = "カスタム Ollama エンドポイント (空欄で自動検出)",
        ["Settings.ProxyEnable"] = "詳細計測プロキシを有効化 (オプトイン / localhost限定)",
        ["Settings.SanitizeExport"] = "エクスポート時にユーザー名・ローカルパス・プライベートIPをマスクする"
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
        ["Btn.StartPause"] = "Start / Pause",
        ["Btn.Refresh"] = "Refresh",
        ["Btn.RunTest"] = "Run Test",
        ["Btn.Cancel"] = "Cancel",
        ["Btn.ExportCsv"] = "Export CSV",
        ["Btn.ExportJson"] = "Export JSON",
        ["Btn.Clear"] = "Clear",
        ["Overview.Title"] = "Overview",
        ["Overview.ChartTitle"] = "Last 120 s | CPU % (Blue) / GPU % (Green) / Generation tok/s (Amber)",
        ["Overview.OllamaSection"] = "Ollama Runtime & Loaded Models",
        ["Overview.NoModels"] = "No models currently loaded in memory.",
        ["Inference.Title"] = "Inference Performance",
        ["Inference.ModeNotice"] = "Read-only monitor mode never alters Ollama or clients. Enable the local opt-in proxy below or in Settings to measure live tok/s and TTFT.",
        ["Inference.EnableProxy"] = "Enable Detailed Proxy Mode (127.0.0.1 only)",
        ["Inference.ChartTitle"] = "Generation speed (tok/s) | Last 120 s, sampled at monitor interval",
        ["Inference.ActiveTitle"] = "Active Inference Requests",
        ["Inference.NoActive"] = "No active inference requests.",
        ["Inference.TestClient"] = "Internal Test Client (Uses Proxy when enabled)",
        ["Placement.Title"] = "Model Placement & Offload",
        ["Placement.Note"] = "Note: /api/ps size/size_vram, log-derived layer offload ratio, and live GPU compute utilization are distinct metrics.",
        ["Placement.Empty"] = "No loaded models. Run a model in Ollama to inspect VRAM/CPU placement and layer offload.",
        ["Hardware.Title"] = "Hardware Monitor",
        ["Hardware.RamSection"] = "Memory (RAM)",
        ["Hardware.ProcessesSection"] = "Top CPU / Ollama Processes",
        ["History.Title"] = "Inference History",
        ["History.Empty"] = "No inference history yet. Completed requests routed through the Detailed Proxy appear here.",
        ["Settings.Title"] = "Settings",
        ["Settings.Interval"] = "Sampling Interval (ms)",
        ["Settings.DarkMode"] = "Dark Mode",
        ["Settings.JapaneseUi"] = "Japanese UI (日本語)",
        ["Settings.OllamaEndpoint"] = "Custom Ollama Endpoint (blank = auto-discover)",
        ["Settings.ProxyEnable"] = "Enable Detailed Inference Proxy (opt-in localhost)",
        ["Settings.SanitizeExport"] = "Sanitize usernames, local paths, and private IPs on export"
    };
}
