# 02. アーキテクチャ

## ソリューション構成

3プロジェクト。UI を持たない Core にロジックを集約し、CLI から同じコードを検証できるようにしている
(オーディオ系のバグは GUI 抜きで再現・切り分けするのが鉄則 → [08-testing.md](08-testing.md))。

```mermaid
graph TD
    subgraph App["GuitarTrainer.App(WPF / 本体)"]
        MW[MainWindow<br/>配線・毎フレームtick]
        GS[GameSession<br/>判定・採点]
        CTL[Controls<br/>Highway / Fretboard / ChordDiagram / Tuner]
        SET[AppSettings<br/>settings.json]
    end
    subgraph Cli["GuitarTrainer.Cli(検証・診断)"]
        CMD[selftest / analyze / make-demo<br/>input-test / duplex-test / play-test / pitch-log]
    end
    subgraph Core["GuitarTrainer.Core(ロジック、依存は NAudio のみ)"]
        subgraph Analysis["Analysis(曲解析)"]
            SA[SongAnalyzer]
            PE[PracticeExercises]
            DF[DifficultyFilter]
        end
        subgraph Audio["Audio(リアルタイム)"]
            IE[InputEngine]
            PL[Player + WSOLA]
            MON[MonitorEngine + AmpSim]
            PD[PitchDetectorMpm]
            DG[DuplexGuard]
        end
        DSP[Dsp<br/>FFT / STFT / HPSS / 中央値]
        PP[ProjectPaths]
    end
    MW --> GS
    MW --> CTL
    MW --> SET
    App --> Core
    Cli --> Core
    Analysis --> DSP
    Audio --> DSP
    IE --> PD
    Core --> NA[NAudio]
```

## フォルダとファイル

```
GuitarTrainer-WPF/
  GuitarTrainer.slnx           ソリューション(SDK10 の dotnet new sln は .slnx を作る)
  Directory.Build.props        Release 成果物を bin\ に集約する設定
  bin/                         GuitarTrainer.exe / GuitarTrainer.Cli.exe + 依存DLL
  songs/                       ユーザーが置く音源
  cache/                       解析結果 JSON・練習ガイドの生成wav
  settings.json                アプリ設定と自己ベスト
  GuitarTrainer.Core/
    Dsp/                       Fft, Stft(+Spectrogram), Hpss, SlidingMedian
    Analysis/                  AnalysisResult, ChordShapes(運指付き), BeatTracker,
                               HarmonicFeatures, ChordEstimator, MelodyExtractor,
                               FretboardMapper, SongAnalyzer, DifficultyFilter,
                               PracticeExercises
    Audio/                     AudioDecoder, PitchDetectorMpm, LiveChroma,
                               WsolaSampleProvider, Player, InputEngine,
                               MonitorEngine, AmpSim(+Biquad), DemoSong, DuplexGuard
    ProjectPaths.cs
  GuitarTrainer.App/           MainWindow / GameSession / Controls / AppSettings
  GuitarTrainer.Cli/           Program.cs(全コマンド+SelfTest)
```

## ビルドと成果物

- `dotnet build -c Release` → **`bin\` に全プロジェクトの成果物を集約**(Directory.Build.props)。
  Debug は従来どおり各プロジェクト配下(IDE デバッグと分離)。
- `UseCommonOutputDirectory` は **NAudio.dll がコピーされなくなる**ため不使用(実測で確認)。

## パス解決(ProjectPaths)

exe の場所から上へたどり、`GuitarTrainer.sln` / `GuitarTrainer.slnx` / `songs/` を持つ
ディレクトリをルートとする。`songs/` と `cache/` はルート直下。
`.slnx` も見るのが重要(見ないと上位リポジトリの songs/ を誤検出する事故があった)。

## データフロー(全体)

```mermaid
flowchart LR
    MP3["songs/*.mp3"] --> SA[SongAnalyzer] --> JSON["cache/*.json"]
    JSON --> DF[DifficultyFilter] --> GS[GameSession]
    GTR[("ギター<br/>IXO12ライン")] --> IE[InputEngine] --> PD[MPMピッチ+オンセット] --> GS
    IE --> MON[AmpSim モニター] --> OUT[("出力デバイス")]
    SONG["曲 / ガイド音源"] --> PL[Player+WSOLA] --> OUT
    GS --> UI["ハイウェイ / 指板 / スコア"]
```
