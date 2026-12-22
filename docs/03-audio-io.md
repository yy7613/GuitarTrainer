# 03. オーディオ入出力

## 入力(InputEngine)

WASAPI 共有モードで直キャプチャ。エコーキャンセル/AGC の類は一切通らない。
このPCでは **WPF の UI(STA)スレッドから WasapiCapture を初期化すると 0x88890008 で全滅、
バックグラウンド(MTA)スレッドからは成功**という実機事象があったため、初期化は必ず `Task.Run` 経由。

```mermaid
flowchart TD
    S["Start(deviceId)"] --> A1["WASAPI イベント駆動 20ms(mix形式)"]
    A1 -- 失敗 --> A2["WASAPI ポーリング 50ms(mix形式)"]
    A2 -- 失敗 --> A3["WASAPI 明示フォーマット<br/>float/16bit × 48k/44.1k"]
    A3 -- 失敗 --> A4["WinMM WaveInEvent 30ms<br/>(互換性最強の最終手段)"]
    A4 -- 失敗 --> E["HRESULT を日本語で説明して throw<br/>(0x88890008 / 0x8889000A / 0x80070005 / 0x88890004)"]
    A1 & A2 & A3 & A4 -- 成功 --> R["リングバッファ(32768 mono)<br/>1024サンプルごとに MPM 検出+オンセット検出"]
    R --> B["BlockAvailable イベント → MonitorEngine(エフェクターとアンプ)"]
```

- 検出結果は `Detection(F0, Clarity, Rms, AtMs)` を参照差し替え(ロックフリー読み)
- オンセット = 音量の急増(×1.9 かつ rms>0.006)/ 無音からの発音 / 音程変化(>0.8半音)。クールダウン60ms

## 再生(Player + WsolaSampleProvider)

```mermaid
flowchart LR
    R[AudioFileReader] --> W["WSOLA タイムストレッチ<br/>窓60ms・±10ms探索・rate 0.25〜1.0<br/>rate=1.0 は素通し"] --> P["PitchShiftProvider<br/>移調 ±12 半音(sinc 再標本化)"] --> O["IWavePlayer<br/>選択時: WasapiOut(shared,150ms)<br/>既定: WaveOutEvent"]
```

### 移調(PitchShiftProvider)

音の高さを p 倍にする再標本化は長さを 1/p にするので、前段の WSOLA を `速度 ÷ p` で動かして相殺する
(音を下げるときは WSOLA が 1.0 倍を超える)。位置対応表もこの段の出力フレームに換算して流すため、画面同期は共通。
高くするときは折り返しを防ぐため sinc のカットオフを 1/p に下げる。移調の変更は出力ごと作り直し、位置を保って続行する。

### 画面同期(再生位置)

WSOLA は「出力フレーム通算 → ソース秒」の対応表(PositionMap)を発行し、
Player が `GetPosition()`(実際に鳴った位置)から逆引き補間する。変速中も正確。

### ロック規約(フリーズ防止・実際に起きたデッドロックの再発防止)

| ロック | 役割 | 規則 |
|---|---|---|
| WSOLA `_sync` | 合成処理 | **PositionMap はロックを離してから発火**(Read 末尾でまとめて) |
| Player `_sync` | ライフサイクル(Load/Seek/Play/出力切替) | UIまたは `Task.Run` のワーカースレッドが取得。**WSOLA `_sync` / `_mapLock` を保持したまま取得しない** |
| Player `_mapLock` | 位置対応表のみ | **リーフロック。保持中に他のロックを取らない** |

違反すると再生開始直後(対応表が空の瞬間)に UI と再生スレッドが相互待ちで固まる(v1で実際に発生)。

### NAudio の罠(重要)

`SampleToWaveProvider` が渡す float[] は**実行時型 byte[]**(WaveBuffer の union ハック)。
`Array.Copy` は実行時型検査で `ArrayTypeMismatchException` を投げ再生スレッドが即死する。
**ISampleProvider.Read の出力バッファへは必ずインデックスで書き込むこと。**

## アンプシミュレーター(MonitorEngine + AmpSim)

入力ブロックを `PedalBoard`([10](10-effects.md))に通して出力デバイスへモニターする。遅延はバッファぶん(実測50〜120ms)。
ゼロレイテンシが必要なら IXO12 のダイレクトモニタ+アンプ・エフェクターオフ。
アンプもボードの 1 台で、以下は `AmpSim` 単体の構成。

```mermaid
flowchart LR
    IN[入力 mono] --> G[ノイズゲート] --> HP[プリHPF 70〜110Hz]
    HP --> D1["tanh 歪み 1段目"] --> D2["(メタルのみ) DCブロック+2段目"]
    D2 --> EQ["3バンドEQ<br/>LowShelf/Peaking/HighShelf"] --> CAB["キャビネットLPF ×2"]
    CAB --> DLY["(リードのみ) ディレイ330ms"] --> LIM["レベル+tanhソフトリミッタ"] --> OUT[出力]
```

| プリセット | ゲイン | 特徴 |
|---|---|---|
| クリーン | 1.0(ほぼ素通し) | +2dB低域/+2.5dB高域、明るいキャビ |
| クランチ | 4.5 | 軽い歪み |
| メタル | 18→14 の2段 | ミッドスクープ −8dB@650Hz・タイトな低域カット・強ゲート |
| リード | 12 | +3dB@900Hz・ディレイ(330ms, fb0.35, mix0.24) |

## IXO12 の入出力同時使用(DuplexGuard)

**単一クロック機のため、Windows 側で入力/出力エンドポイントの「既定の形式」のレートが
食い違っていると、後から開いた方が必ず 0x88890008 で失敗する**(実測: IN 44100 / OUT 48000 で全滅。
WASAPI 排他も Steinberg ドライバは拒否)。

```mermaid
flowchart TD
    T["入力開始失敗 or 出力切替 or 入力デバイス変更"] --> C{"DuplexGuard.CheckMismatch<br/>同一物理デバイス?(名前の括弧内で判定)<br/>かつ MixFormat のレート不一致?"}
    C -- いいえ --> OK[何もしない]
    C -- はい --> DLG["ダイアログ表示:<br/>A. サウンド設定で両方を同レートに揃える<br/>B. 出力を別デバイスにする<br/>+ mmsys.cpl をワンクリックで開く"]
```

出力デバイスが開けなかった場合は既定デバイスへフォールバックし、**無言にせず**ステータスに明示する
(`Player.OutputFellBack`)。
