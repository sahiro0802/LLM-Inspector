# LLM Inspector

[![Build and Unit Tests](https://github.com/your-org/LLM-Inspector/actions/workflows/ci.yml/badge.svg)](https://github.com/your-org/LLM-Inspector/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> **v0.1.0-alpha.1** — ローカルLLM（Ollama）の推論状況、ハードウェア使用状況、CPU/GPUオフロード配置をリアルタイムに可視化する、LLM専用タスクマネージャー。

[English README is here (README.md)](README.md)

![Overview](docs/screenshots/01-overview.png)

## プロジェクトの目的

LLM Inspectorは既存のチャットアプリを置き換えるものではありません。普段使っているOllamaクライアント（CLI、WebUI、IDE拡張など）と併用できる、軽量・独立した監視・診断ツールです。

## 主な機能 (v0.1.0-alpha.1)

- **Windows 11 タスクマネージャー風UI**: ダーク/ライトモード、日本語/英語切替、左側ナビゲーション（`Overview`, `Inference`, `Model Placement`, `Hardware`, `History`, `Settings`）、カスタム軽量リアルタイムグラフ、色だけに依存しない信頼性タグ表示。
- **Phase 1 — ハードウェア監視**:
  - **CPU**: 名称、全体/コア別使用率、クロック（算出値）、温度（非管理者権限で取得不可時は `Unavailable` 明示）、プロセス別使用率。
  - **GPU (NVIDIA NVML + Windows WDDM補完)**: 複数GPU個別表示、GPU使用率、VRAM使用量/容量、メモリコントローラ使用率、温度、消費電力/電力制限、GPU/メモリクロック、PCIe TX/RX速度、リンク世代/幅、ファン速度、プロセス別GPU使用状況。
  - **RAM**: 総容量、使用量、空き容量、Ollama関連プロセスのメモリ使用量。
  - **監視間隔**: 250ms / 500ms / 1000ms（既定）/ 2000ms。
- **Phase 2 — Ollama連携（読み取り専用）**:
  - カスタムURL、`OLLAMA_HOST`、稼働中プロセスのTCPリスナー、`127.0.0.1:11434` の順で自動検出。
  - `/api/ps` の `size` / `size_vram`、CPU側推定配置量、ログ由来のレイヤーオフロード率、KVキャッシュ容量、コンテキスト設定長、実際のGPU演算負荷を厳密に分離して表示。
  - ログローテーション・古いログ（`Stale`）除外に対応。Ollamaの再起動・設定変更・無断アンロードは行いません。
- **Phase 3 — 推論パフォーマンス監視**:
  - **通常監視モード（既定）**: 既存クライアントやOllama設定を変更せず読み取り専用で監視。
  - **詳細計測モード（オプトインローカルプロキシ `127.0.0.1:11435`）**: ストリーミング透過、生成途中のBPE推定tok/s（完了時はOllama公式 `eval_count`/`eval_duration` を優先）、TTFT、最初の表示可能回答までの時間（`thinking` と分離）、並列リクエスト識別、キャンセル・エラー透過、内部テストクライアント搭載。
- **データ信頼性とプライバシー**:
  - 全メトリクスに `[M] Measured` / `[D] Derived` / `[E] Estimated` / `[U] Unavailable` / `[S] Stale` と取得元・単位・時刻を記録。
  - テレメトリ送信なし、プロンプト本文非保存、CSV/JSONエクスポート時のユーザー名・ローカルパス・プライベートIP自動マスク。

## ビルドとテスト

```powershell
dotnet build LlmInspector.slnx -c Release
dotnet test LlmInspector.slnx -c Release --filter "Category!=RealMachine"
```

## ドキュメント

- [アーキテクチャ (英語)](docs/architecture.md)
- [計測方法とメトリクス定義 (英語)](docs/metrics-and-methodology.md)
- [既知の制限事項 (英語)](docs/known-limitations.md)
- [第三者ライブラリライセンス一覧](THIRD_PARTY_NOTICES.md)
- [セキュリティポリシー](SECURITY.md)
- [コントリビューションガイド](CONTRIBUTING.md)
