using GuitarTrainer.Core.Audio;
using GuitarTrainer.Core.Dsp;

namespace GuitarTrainer.Core.Analysis;

/// <summary>
/// 音源ファイル(mp3/wav 等)→ コード進行・メロディー・TAB 用データ。
/// パイプライン:
///   1. デコード(mono 22.05kHz) → STFT → HPSS でハーモニック成分を分離
///   2. オンセットからビートトラッキング(テンポ・拍・小節線)
///   3. ビート同期クロマ + 24 テンプレート + Viterbi → コード進行
///   4. 倍音サリエンス + Viterbi 追跡 → ノート化 → 弦・フレット割当(DP)
///   5. コードとノートから調(転調位置を含む)を推定
/// </summary>
public static class SongAnalyzer
{
    public const int Sr = 22050;
    public const int Hop = 512;

    public static AnalysisResult Analyze(string path, Action<double, string>? progress = null,
                                         TranscribeTarget target = TranscribeTarget.Melody)
    {
        progress?.Invoke(0.03, "読み込み中…");
        var y = AudioDecoder.DecodeMono(path, Sr);
        double duration = (double)y.Length / Sr;
        AnalysisConstraints.ValidateDuration(duration);

        double tuning = PitchSalience.EstimateTuning(y, Sr);

        progress?.Invoke(0.10, "STFT 計算中…");
        var stft = Stft.Compute(y, Sr, 2048, Hop, 2048);
        var magFull = stft.Magnitude();   // オンセット用に HPSS 前の振幅を確保

        progress?.Invoke(0.18, "ハーモニック/パーカッシブ分離中…");
        Hpss.KeepHarmonic(stft);
        var yHarm = Stft.Inverse(stft, y.Length);

        progress?.Invoke(0.30, "ビート解析中…");
        var (tempo, beats) = BeatTracker.Track(magFull, Sr, Hop);

        // フレーム RMS(最大 0dB 基準)
        int rmsFrames = Math.Max(1, y.Length / Hop);
        var rmsDb = new double[rmsFrames];
        double maxDb = double.MinValue;
        for (int t = 0; t < rmsFrames; t++)
        {
            double s = 0;
            int a = t * Hop, b = Math.Min(y.Length, a + Hop);
            for (int i = a; i < b; i++) s += (double)y[i] * y[i];
            rmsDb[t] = 20 * Math.Log10(Math.Sqrt(s / Math.Max(1, b - a)) + 1e-9);
            if (rmsDb[t] > maxDb) maxDb = rmsDb[t];
        }
        for (int t = 0; t < rmsFrames; t++) rmsDb[t] -= maxDb;
        double RmsDbAt(double time) =>
            rmsDb[Math.Clamp((int)(time * Sr / Hop), 0, rmsFrames - 1)];

        progress?.Invoke(0.40, "クロマ計算中…");
        var feats = HarmonicFeatures.Compute(yHarm, Sr, Hop, tuning);

        progress?.Invoke(0.55, "コード進行を推定中…");
        var chords = ChordEstimator.Estimate(feats, beats, duration, RmsDbAt);

        progress?.Invoke(0.70, "メロディー軌跡を追跡中…");
        var (low, high) = MelodyExtractor.Range(target);
        var salience = PitchSalience.Compute(y, Sr, Hop, low, high, tuning, target);
        var notes = MelodyExtractor.Extract(salience, target);

        // 調が分かると長調/短調の和音の取り違えを減らせるので、コードだけもう一度見直す
        progress?.Invoke(0.88, "調を推定中…");
        var keys = KeyEstimator.Estimate(chords, notes, duration);
        chords = ChordEstimator.Estimate(feats, beats, duration, RmsDbAt, keys);
        keys = KeyEstimator.Estimate(chords, notes, duration);

        progress?.Invoke(0.92, "運指を割当中…");
        FretboardMapper.Assign(notes);

        var bars = beats.Where((_, i) => i % 4 == 0).ToArray();
        var result = new AnalysisResult
        {
            File = Path.GetFileName(path),
            Duration = Math.Round(duration, 3),
            Tempo = Math.Round(tempo, 1),
            Beats = beats.Select(b => Math.Round(b, 3)).ToArray(),
            Bars = bars.Select(b => Math.Round(b, 3)).ToArray(),
            Tuning = MusicNames.OpenStrings.Select(MusicNames.NoteName).ToArray(),
            Chords = chords,
            Notes = notes,
            Version = AnalysisResult.CurrentVersion,
            Keys = keys,
            TuningCents = Math.Round(tuning, 1),
            Target = target,
        };
        result.Respell();
        progress?.Invoke(1.0, "完了");
        return result;
    }

    /// <summary>解析してキャッシュ(cache/<name>.json)に保存。キャッシュ有効ならそれを返す。</summary>
    public static AnalysisResult AnalyzeCached(
        string fileName, Action<double, string>? progress = null, bool force = false,
        TranscribeTarget target = TranscribeTarget.Melody)
    {
        var cachePath = ProjectPaths.CachePathFor(fileName);
        if (!force && ProjectPaths.IsAnalyzed(fileName))
        {
            progress?.Invoke(1.0, "キャッシュ済み");
            return AnalysisResult.FromJson(File.ReadAllText(cachePath));
        }
        var result = Analyze(Path.Combine(ProjectPaths.Songs, fileName), progress, target);
        File.WriteAllText(cachePath, result.ToJson());
        return result;
    }
}
