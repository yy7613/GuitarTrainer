# 10. エフェクター

`MonitorEngine` が入力(または試聴用の内蔵フレーズ)を `PedalBoard` に通し、ステレオで出力する。
**採点には、エフェクターを通る前の音を使う**ので、どんな音作りをしても判定は変わらない。

> 「〜系」は手本にした実機の名前。回路や公開仕様をもとに独自に実装したもので、各メーカーの製品ではなく、提携もない。

## 再現の方針と、どこまで合わせたか

信号の 1.0 を 1V とみなし、回路の電圧をそのまま計算する。歪みは 4 倍オーバーサンプリングの中で解く。

| 機種 | 手本 | モデル | 根拠 |
|---|---|---|---|
| オーバードライブ | TS808 | 帰還ダイオードの節点を毎サンプル解く。720Hz の HPF、アクティブトーン | 回路定数 [1] |
| スーパーオーバードライブ | SD-1 | 同上、ダイオードが 2:1 の非対称 | 構成 [2]。DRIVE まわりの定数は未確認 |
| ディストーション | DS-1 | トランジスタ段 35dB → オペアンプ → 対地ダイオード → 混合トーン | 回路定数 [3]。トランジスタの飽和点は近似 |
| ファットディストーション | RAT | LM308 の帯域とスルーレートを帰還回路ごと解く。FILTER 475Hz〜32kHz | [4]。C の値の一部は未確認 |
| サステインファズ | Big Muff V3 | 帰還ダイオード段 ×2 + 1kHz の谷 | 利得と遮断周波数 [5] |
| ビンテージファズ | Fuzz Face | 2 段の飽和とバイアスのずれ | **近似モデル**。利得の目安だけ [6] |
| メタルディストーション | MT-2 | 歪み前 960Hz の山、後ろに 105Hz / 4.9kHz、3 バンド EQ | 中心周波数・Q・利得 [7]。後段の山の高さは推定 |
| ノイズサプレッサー | NS-2 | 歪む前の音で開閉 | **動作を模したもの** |
| コンプレッサー | CS-3 | 8:1、VCA | **動作を模したもの** |
| ワウ | Cry Baby | 450Hz〜1.6kHz、最大 18dB | [8]。Q は近似 |
| 7 バンド EQ | GE-7 | 6 つの山 + 6.4k の棚、±15dB | 仕様 [9]、Q は 200Hz の回路定数から [10] |
| オクターブ | OC-2 | 山で切り替わるフリップフロップで極性反転 | 方式 [11] |
| フェイザー | Phase 90 | オールパス 4 段 + 帰還 | 段数と構成。掃引範囲と帰還量は推定 |
| コーラス | CE-2 | BBD、三角波、原音 1:1、6.7kHz | [12]。揺れ幅は推定 |
| フランジャー | BF-2 | 1〜13ms、帰還つき BBD | 範囲は近い機種の仕様からの推定 |
| トレモロ | TR-2 | 周期 90〜900ms、三角波〜矩形波 | 仕様 [13] |
| アナログディレイ | DM-2 | 最大 300ms、長いほど暗い、発振 | 最大値 [14]。帯域の数値は推定 |
| デジタルディレイ | DD-3 | 50 / 200 / 800ms、40Hz〜7kHz | 仕様 [15] |
| リバーブ | RV 系 | 遅延線 8 本の残響網、3 タイプ | **独自の方式**。特定の機種の再現ではない |

実機は部品の個体差・電池の電圧・つなぐ機材でも音が変わる。実機の録音との比較はしていない。

## 検証(selftest)

`drives` / `modulation` / `dynamics` / `space` / `board`。回路の計算値との比較が中心。

| 項目 | 結果 |
|---|---|
| TS の周波数特性 30 点 | 計算との差 最大 0.26dB |
| RAT の最大利得の曲線 | 最大 0.16dB |
| DS-1 / Big Muff のトーンの谷 | 634Hz(計算 646Hz)/ 1005Hz(文献 約 1kHz) |
| 折り返し雑音(4.1kHz、歪み最大) | 最も悪い機種で −56dB |
| ディレイ時間、トレモロの速さ、ワウの範囲、EQ の利得 | 仕様どおり |
| 処理時間 | 最も重いプリセットで実時間の約 5% |

## 作るときの注意

- つまみは UI スレッド、音は入力スレッド。並びは配列の差し替えで渡す(ロック不要)
- 係数を変えてもフィルターの状態は消さない(`Biquad.Set`)。消すと、つまみを回すたびに音が途切れる
- 1 次のフィルターに `Biquad.Analog` を使わない(円周上で極と零点が打ち消し合い、丸め誤差がたまる)。`Rc` を使う
- 出口の `Limit` は外さない。ディレイの発振はここで止まる

## 参考

[1] https://www.electrosmash.com/posts/tube-screamer-analysis/  
[2] https://www.scribd.com/document/475021949/Boss-SD-1-2  
[3] https://www.electrosmash.com/posts/boss-ds1-distortion-anaysis/  
[4] https://cushychicken.github.io/ltspice-proco-rat  
[5] https://www.electrosmash.com/posts/big-muff-pi-analysis/  
[6] https://www.electrosmash.com/posts/fuzz-face-analysis/  
[7] https://electricdruid.net/boss-mt-2-metal-zone-pedal-analysis/  
[8] https://www.electrosmash.com/posts/crybaby-gcb-95-analysis/  
[9] https://www.boss.info/us/products/ge-7/  
[10] https://cushychicken.github.io/ltspice-boss-ge7-equalizer  
[11] https://wikipedia.com/wiki/Octaver  
[12] https://www.electrosmash.com/posts/boss-ce2-analysis/  
[13] https://www.zzounds.com/a--3981088/item--BOSTR2  
[14] https://articles.boss.info/echoes-in-time-the-history-of-boss-delay-pedals/  
[15] https://support.roland.com/hc/en-us/articles/201929349-DD-2-Specifications (DD-3 は DD-2 と同じ回路)  
