using GuitarTrainer.Core.Analysis;
using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// Karplus-Strong の撥弦でデモ曲(C→G→Am→F ×2、90BPM・8小節)を合成して
/// songs/demo_cgaf.wav に書き出す。正解のコード進行が既知なので解析の自己検証にも使う。
/// </summary>
public static class DemoSong
{
    public const string FileName = "demo_cgaf.wav";
    const int Sr = 44100;
    const double Bpm = 90;
    static readonly double Beat = 60.0 / Bpm;
    static readonly double Bar = Beat * 4;

    public static readonly string[] Progression = ["C", "G", "Am", "F", "C", "G", "Am", "F"];

    public static string Create()
    {
        var chordMap = new Dictionary<string, (int Root, string Quality)>
        {
            ["C"] = (0, "maj"), ["G"] = (7, "maj"), ["Am"] = (9, "min"), ["F"] = (5, "maj"),
        };
        var melodyBars = new Dictionary<string, int[]>
        {
            ["C"] = [72, 76, 79, 76], ["G"] = [74, 71, 74, 79],
            ["Am"] = [76, 72, 69, 72], ["F"] = [77, 81, 77, 72],
        };

        double total = Bar * Progression.Length + 2.0;
        var mix = new float[(int)(Sr * total)];
        var rng = new Random(7);

        for (int barI = 0; barI < Progression.Length; barI++)
        {
            double t0 = barI * Bar;
            var (root, quality) = chordMap[Progression[barI]];
            var frets = ChordShapes.ShapeFor(root, quality);
            Strum(mix, frets, t0, Bar * 0.95, 0.28, rng);
            Strum(mix, frets, t0 + 2 * Beat, Bar * 0.45, 0.20, rng);
            var mel = melodyBars[Progression[barI]];
            for (int k = 0; k < mel.Length; k++)
                Add(mix, Pluck(MusicNames.MidiToHz(mel[k]), Beat * 0.9, 0.997, 0.55, rng),
                    t0 + k * Beat);
        }

        float peak = mix.Max(Math.Abs);
        if (peak > 0)
            for (int i = 0; i < mix.Length; i++) mix[i] *= 0.9f / peak;

        var path = Path.Combine(ProjectPaths.Songs, FileName);
        using (var w = new WaveFileWriter(path, new WaveFormat(Sr, 16, 1)))
            w.WriteSamples(mix, 0, mix.Length);
        return path;
    }

    /// <summary>テスト用: 倍音を含む撥弦1音を合成(ピッチ検出器の自己検証に使う)。</summary>
    public static float[] RenderPluck(double freq, double durationSec) =>
        Pluck(freq, durationSec, 0.997, 0.8, new Random(11));

    /// <summary>
    /// 音の途中で高さが変わる撥弦(チョーキング・スライド・ビブラートのお手本)。
    /// semitones(秒) が元の高さからのずれ。録音した 1 音を可変速で読み直す。
    /// </summary>
    public static float[] RenderGlide(double freq, double durationSec, Func<double, double> semitones)
    {
        var src = RenderPluck(freq, durationSec * 1.6);
        var o = new float[(int)(Sr * durationSec)];
        double pos = 0;
        for (int i = 0; i < o.Length && pos < src.Length - 1; i++)
        {
            int k = (int)pos;
            o[i] = (float)(src[k] + (src[k + 1] - src[k]) * (pos - k));
            pos += Math.Pow(2, semitones((double)i / Sr) / 12);
        }
        return o;
    }

    /// <summary>Karplus-Strong(周期ブロックごとに減衰平均)。</summary>
    static float[] Pluck(double freq, double dur, double decay, double level, Random rng)
    {
        int n = (int)(Sr * dur);
        int p = Math.Max(2, (int)Math.Round(Sr / freq));
        var cur = new double[p];
        double mean = 0;
        for (int i = 0; i < p; i++) { cur[i] = rng.NextDouble() * 2 - 1; mean += cur[i]; }
        mean /= p;
        for (int i = 0; i < p; i++) cur[i] -= mean;

        var outp = new float[n];
        int pos = 0;
        var next = new double[p];
        while (pos < n)
        {
            int m = Math.Min(p, n - pos);
            for (int i = 0; i < m; i++) outp[pos + i] = (float)cur[i];
            for (int i = 0; i < p; i++)
                next[i] = decay * 0.5 * (cur[i] + cur[(i - 1 + p) % p]);
            (cur, next) = (next, cur);
            pos += m;
        }
        int attack = (int)(0.003 * Sr);
        for (int i = 0; i < Math.Min(attack, n); i++) outp[i] *= (float)i / attack;
        for (int i = 0; i < n; i++) outp[i] *= (float)level;
        return outp;
    }

    static void Add(float[] mix, float[] sig, double t)
    {
        int a = (int)(t * Sr);
        int b = Math.Min(mix.Length, a + sig.Length);
        for (int i = a; i < b; i++) mix[i] += sig[i - a];
    }

    /// <summary>コードフォームを 12ms ずらしで低音弦から撥く。</summary>
    static void Strum(float[] mix, int[] frets, double t, double dur, double level, Random rng)
    {
        for (int s = 0; s < 6; s++)
        {
            if (frets[s] < 0) continue;
            double freq = MusicNames.MidiToHz(MusicNames.OpenStrings[s] + frets[s]);
            Add(mix, Pluck(freq, dur, 0.996, level, rng), t + 0.012 * s);
        }
    }
}
