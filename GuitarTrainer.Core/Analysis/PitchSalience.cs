using GuitarTrainer.Core.Dsp;

namespace GuitarTrainer.Core.Analysis;

/// <summary>半音ごとのピッチらしさ(サリエンス)の時系列。採譜の入力。</summary>
public sealed class SalienceMap
{
    public required int Low;              // 列 0 の MIDI ノート
    public required double[][] Value;     // [frame][半音]  圧縮振幅の倍音和 − 半倍音ペナルティ
    public required double[][] Partial;   // [frame][半音]  線形振幅の倍音エネルギー(弾き直し検出用)
    public required double[] Onset;       // アタックの強さ(正規化済み。1 以上で明確なアタック)
    public required double FrameDur;
    public int Notes => Value.Length == 0 ? 0 : Value[0].Length;
}

/// <summary>
/// 倍音和サリエンス。オクターブを取り違えないための要点は 2 つ:
///   - 振幅を平方根で圧縮し、基音が弱い音(実弦・歪み)でも倍音の「並び」で当てる
///   - 候補の 0.5, 1.5, 2.5 倍にも成分があれば、本当の基音は 1 オクターブ下なので減点する
/// HPSS 後の信号は 400ms の中央値で短い音が消えるため、ここでは原信号を使う。
/// </summary>
public static class PitchSalience
{
    const int Win = 3072;
    const int NFft = 16384;
    const int Harmonics = 8;
    const double Decay = 0.78;        // 高次倍音ほど軽く
    const double HalfPenalty = 0.40;  // 0.5, 1.5, 2.5 倍の成分
    const double OddPenalty = 0.27;   // 1/3・1/5・1/7 刻みの成分(ギター単体のみ。伴奏があると誤爆する)
    static readonly int[] Divisors = [3, 5, 7];

    public static SalienceMap Compute(float[] y, int sr, int hop, int low, int high, double tuningCents,
                                      TranscribeTarget target)
    {
        int frames = Math.Max(1, y.Length / hop + 1);
        int notes = high - low + 1;
        double binHz = (double)sr / NFft;
        var window = Stft.Hann(Win);
        var value = new double[frames][];
        var partial = new double[frames][];

        // 参照する周波数 bin は全フレーム共通なので先に求める(±1/4 半音の 3 点)
        double oddW = target == TranscribeTarget.Guitar ? OddPenalty : 0;
        double[] offs = [-0.25, 0, 0.25];
        var f0s = new double[notes, offs.Length];
        for (int m = 0; m < notes; m++)
            for (int o = 0; o < offs.Length; o++)
                f0s[m, o] = MusicNames.MidiToHz(low + m + tuningCents / 100 + offs[o]) / binHz;

        Parallel.For(0, frames,
            () => (Re: new double[NFft], Im: new double[NFft], Mag: new double[NFft / 2 + 1], Cmp: new double[NFft / 2 + 1]),
            (t, _, buf) =>
            {
                Array.Clear(buf.Re);
                Array.Clear(buf.Im);
                int start = t * hop - Win / 2;
                for (int i = 0; i < Win; i++)
                {
                    int k = start + i;
                    if (k >= 0 && k < y.Length) buf.Re[i] = y[k] * window[i];
                }
                Fft.Forward(buf.Re, buf.Im);
                for (int f = 0; f < buf.Mag.Length; f++)
                {
                    buf.Mag[f] = Math.Sqrt(buf.Re[f] * buf.Re[f] + buf.Im[f] * buf.Im[f]);
                    buf.Cmp[f] = Math.Sqrt(buf.Mag[f]);
                }

                var v = new double[notes];
                var p = new double[notes];
                for (int m = 0; m < notes; m++)
                {
                    double best = 0;
                    for (int o = 0; o < offs.Length; o++)
                    {
                        double x = f0s[m, o], s = 0, half = 0, w = 1;
                        for (int h = 1; h <= Harmonics; h++)
                        {
                            s += w * At(buf.Cmp, x * h);
                            half += w * At(buf.Cmp, x * (h - 0.5));
                            w *= Decay;
                        }
                        // 3・5・7 倍音を基音と取り違えたときは、その 1/3・1/5・1/7 刻みに成分が並ぶ
                        double odd = 0;
                        foreach (int d in Divisors)
                        {
                            double r = 0;
                            for (int j = 1; j < d; j++) r += At(buf.Cmp, x * j / d);
                            odd = Math.Max(odd, r / (d - 1));
                        }
                        best = Math.Max(best, s - HalfPenalty * half - oddW * odd * Harmonics);
                    }
                    v[m] = best;
                    for (int h = 1; h <= 4; h++) p[m] += At(buf.Mag, f0s[m, 1] * h);
                }
                value[t] = v;
                partial[t] = p;
                return buf;
            },
            _ => { });

        return new SalienceMap
        {
            Low = low, Value = value, Partial = partial,
            Onset = OnsetCurve(y, hop, frames),
            FrameDur = (double)hop / sr,
        };
    }

    static double At(double[] a, double x)
    {
        int i = (int)x;
        if (i + 1 >= a.Length) return 0;
        double fr = x - i;
        return a[i] * (1 - fr) + a[i + 1] * fr;
    }

    /// <summary>短い窓(46ms)のスペクトルフラックス。局所平均を引いて標準偏差で割る。</summary>
    static double[] OnsetCurve(float[] y, int hop, int frames)
    {
        const int n = 1024;
        var win = Stft.Hann(n);
        var mags = new double[frames][];
        Parallel.For(0, frames, t =>
        {
            var re = new double[n];
            var im = new double[n];
            int start = t * hop - n / 2;
            for (int i = 0; i < n; i++)
            {
                int k = start + i;
                if (k >= 0 && k < y.Length) re[i] = y[k] * win[i];
            }
            Fft.Forward(re, im);
            var m = new double[n / 2];
            for (int f = 0; f < m.Length; f++)
                m[f] = Math.Log(1 + 20 * Math.Sqrt(re[f] * re[f] + im[f] * im[f]));
            mags[t] = m;
        });
        var flux = new double[frames];
        for (int t = 1; t < frames; t++)
            for (int f = 0; f < n / 2; f++)
                flux[t] += Math.Max(0, mags[t][f] - mags[t - 1][f]);

        var outp = new double[frames];
        double mean = flux.Average();
        double std = Math.Sqrt(flux.Select(x => (x - mean) * (x - mean)).Average()) + 1e-9;
        for (int t = 0; t < frames; t++)
        {
            int a = Math.Max(0, t - 12), b = Math.Min(frames - 1, t + 12);
            double local = 0;
            for (int k = a; k <= b; k++) local += flux[k];
            outp[t] = (flux[t] - local / (b - a + 1)) / std;
        }
        return outp;
    }

    /// <summary>
    /// 音源全体のチューニングずれ(A4=440 からのセント、−50〜+50)。
    /// スペクトルの山が半音からどれだけずれているかの円周平均で求める。
    /// </summary>
    public static double EstimateTuning(float[] y, int sr)
    {
        const int n = 8192;
        var win = Stft.Hann(n);
        double binHz = (double)sr / n;
        int count = Math.Clamp(y.Length / n, 1, 300);
        double sx = 0, sy = 0;
        var gate = new object();
        Parallel.For(0, count, c =>
        {
            int start = (int)((long)(y.Length - n) * c / Math.Max(1, count - 1));
            var re = new double[n];
            var im = new double[n];
            for (int i = 0; i < n; i++)
                if (start + i >= 0 && start + i < y.Length) re[i] = y[start + i] * win[i];
            Fft.Forward(re, im);
            var mag = new double[n / 2];
            for (int f = 0; f < mag.Length; f++) mag[f] = Math.Sqrt(re[f] * re[f] + im[f] * im[f]);
            double max = mag.Max(), lx = 0, ly = 0;
            if (max < 1e-3) return;
            for (int f = (int)(150 / binHz); f < (int)(2000 / binHz); f++)
            {
                if (mag[f] < 0.1 * max || mag[f] <= mag[f - 1] || mag[f] < mag[f + 1]) continue;
                double a = Math.Log(mag[f - 1] + 1e-12), b = Math.Log(mag[f] + 1e-12), d = Math.Log(mag[f + 1] + 1e-12);
                double den = a - 2 * b + d;
                double midi = MusicNames.HzToMidi((f + (den != 0 ? 0.5 * (a - d) / den : 0)) * binHz);
                double phase = 2 * Math.PI * (midi - Math.Round(midi)), w = Math.Sqrt(mag[f] / max);
                lx += w * Math.Cos(phase);
                ly += w * Math.Sin(phase);
            }
            lock (gate) { sx += lx; sy += ly; }
        });
        return sx == 0 && sy == 0 ? 0 : Math.Atan2(sy, sx) / (2 * Math.PI) * 100;
    }
}
