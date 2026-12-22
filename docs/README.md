# Guitar Trainer ドキュメント

エレキギター練習アプリ(C# / WPF)の仕様・設計資料。実装と実機検証(Steinberg IXO12)に基づく。

| ファイル | 内容 |
|---|---|
| [01-overview.md](01-overview.md) | 概要・機能一覧・技術スタックの選定理由 |
| [02-architecture.md](02-architecture.md) | ソリューション構成・レイヤ図・ビルド/パス解決 |
| [03-audio-io.md](03-audio-io.md) | オーディオ入出力(WASAPI入力・WSOLA再生・アンプシミュ・IXO12入出力同時使用) |
| [04-analysis.md](04-analysis.md) | 曲解析パイプライン(mp3 → コード進行/メロディー/TAB) |
| [05-pitch-detection.md](05-pitch-detection.md) | リアルタイムピッチ検出(MPM)と「E4基準」オクターブ方針の経緯 |
| [06-game-judgment.md](06-game-judgment.md) | 判定仕様(リズムゲーム式)・難易度・スコア |
| [07-ui.md](07-ui.md) | 画面構成・モード・練習ガイド・設定永続化 |
| [08-testing.md](08-testing.md) | 自己検証(selftest)・診断コマンド・実機で踏んだ罠カタログ |
| [09-lessons.md](09-lessons.md) | レッスン教材・奏法の判定・学習の記録 |
| [10-effects.md](10-effects.md) | エフェクターの再現方針・根拠・検証 |

## 読み方の目安

- 全体像をつかむ → 01 → 02
- 音が出ない/デバイス問題を調べる → 03 と 08
- 譜面の質(コード・メロディー抽出)を改善する → 04
- 「反応がおかしい」系を追う → 05 → 06 → 08 の順
