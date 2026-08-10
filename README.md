# Guitar Trainer 🎸

Windows 向けのエレキギター練習アプリです。曲を解析してコード進行・メロディー・TAB 用データを作成し、流れる譜面に合わせた演奏をリアルタイムに判定します。

> 現在は Windows での利用を対象に開発しています。Steinberg IXO12 で実機確認済みですが、WASAPI 対応の入力デバイスでも利用できます。

## スクリーンショット

![Guitar Trainer の画面](docs/images/initial-screen.png)

## 主な機能

- 音源からテンポ、コード進行、メロディーを解析し、ギターの運指へ割り当て
- TAB 譜ハイウェイと指板表示によるメロディー／コード練習
- タイミングと音名を使った PERFECT / GOOD / MISS 判定
- チューナー、弦ごとチェック、アンプシミュレーター
- コードチェンジ、スケール、運指を練習できるガイド音源の生成
- 速度変更、A-B ループ、難易度、判定タイミング補正、自己ベスト保存

## 動作環境

- Windows 11
- [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0)
- ギター入力用のオーディオインターフェースまたは WASAPI 対応入力デバイス

音源は mp3 / wav / m4a など、Windows Media Foundation で読み込める形式に対応します。FLAC / OGG には対応していません。
解析できる音源の長さは1秒以上、20分以下です。

## はじめ方

```powershell
git clone https://github.com/yy7613/GuitarTrainer-WPF.git
cd GuitarTrainer-WPF
dotnet build -c Release
.\bin\GuitarTrainer.exe
```

依存パッケージはビルド時に自動復元されます。Release ビルドの実行ファイルはリポジトリ直下の `bin\` に出力されます。

開発時は次のコマンドでも起動できます。

```powershell
dotnet run --project GuitarTrainer.App -c Release
```

## 使い方

1. `songs/` に音源をコピーし、アプリの更新ボタンを押します。音源がなければ「デモ曲生成」を使えます。
2. 曲を選び「解析」を押します。解析結果は `cache/` に保存され、次回以降は再利用されます。
3. 入力デバイスを選び「入力開始」を押します。
4. 再生を開始し、判定線に届くノートに合わせて演奏します。

### 練習モード

| モード | 内容 |
|---|---|
| メロディー練習 | 単音の TAB 譜と指板を表示し、アタックのタイミングと音名で判定します。 |
| コード練習 | コード進行とダイアグラムを表示し、入力のクロマを照合して判定します。 |
| チューナー | 曲なしで使えるチューナーです。6 弦から 1 弦まで順に確認できます。 |

### 練習ガイド

ツールバーの「ガイド」からメニューと BPM を選ぶと、譜面とガイド音源をその場で生成して練習できます。コードチェンジ、クロマチック 1234、ドレミ、A マイナーペンタトニックを用意しています。

## 開発・検証

CLI では、GUI を起動せずに解析エンジンを検証・診断できます。

```powershell
dotnet run --project GuitarTrainer.Cli -c Release -- selftest
dotnet run --project GuitarTrainer.Cli -c Release -- make-demo
dotnet run --project GuitarTrainer.Cli -c Release -- analyze songs/demo_cgaf.wav --print
```

利用可能な診断コマンドと手動確認の手順は [テスト・診断資料](docs/08-testing.md) を参照してください。

## プロジェクト構成

```text
GuitarTrainer.App/    WPF アプリケーション（画面、演奏判定、表示コントロール）
GuitarTrainer.Cli/    解析・診断用 CLI
GuitarTrainer.Core/   解析、DSP、オーディオ入出力の共通ロジック
docs/                 設計、音声処理、判定仕様、検証資料
songs/                ローカルで追加する音源（Git 管理対象外）
cache/                解析結果と生成した練習音源（Git 管理対象外）
```

## ドキュメント

設計の全体像と各機能の詳細は [docs/README.md](docs/README.md) から確認できます。

- [概要と技術構成](docs/01-overview.md)
- [アーキテクチャ](docs/02-architecture.md)
- [オーディオ入出力](docs/03-audio-io.md)
- [曲解析パイプライン](docs/04-analysis.md)
- [リアルタイムピッチ検出](docs/05-pitch-detection.md)
- [演奏判定](docs/06-game-judgment.md)
- [UI と練習ガイド](docs/07-ui.md)
- [テストと診断](docs/08-testing.md)

## コントリビュート

不具合報告や改善提案を歓迎します。開発時の確認手順は [CONTRIBUTING.md](CONTRIBUTING.md) を参照してください。

## ライセンス

このプロジェクトは [MIT License](LICENSE) のもとで公開されています。
