using GuitarTrainer.Core.Dsp;

namespace GuitarTrainer.Core.Analysis;

/// <summary>
/// ハーモニック成分の 4096 窓 STFT(16384 ゼロパディング)から、
/// フレームごとのクロマ(コード用)と倍音サリエンス候補(メロディー用)を
/// ストリーミングで一括計算する。スペクトル全体は保持しない(メモリ対策)。
/// </summary>
public sealed class FrameFeatures
{
    public required double[][] Chroma;                    // T × 12
    public required (double Midi, double Sal)[][] Cands;  // フレームごとの候補ピーク(降順)
    public required double[] FrameMax;                    // サリエンス列の最大値
    public required double FrameDur;                      // 秒/フレーム
}

public static class HarmonicFeatures
{
    const int Win = 4096;
    const int NFft = 16384;

    // サリエンス格子: C3(48)〜E6(88) を 1/3 半音刻み
    const double GridLo = 48.0, GridHi = 88.0, GridStep = 1.0 / 3.0;
    static readonly double[] HarmWeights = [1.0, 0.6, 0.4, 0.25];

    public static FrameFeatures Compute(float[] yHarm, int sr, int hop)
    {
        int half = Win / 2;
        int frames = Math.Max(1, (yHarm.Length + 2 * half - Win) / hop + 1);
        double binHz = (double)sr / NFft;
        var window = Stft.Hann(Win);
        int gridN = (int)Math.Round((GridHi - GridLo) / GridStep) + 1;

        var chroma = new double[frames][];
        var cands = new (double, double)[frames][];
        var frameMax = new double[frames];

        Parallel.For(0, frames,
            () => (Re: new double[NFft], Im: new double[NFft],
                   Mag: new double[NFft / 2 + 1], Sal: new double[gridN]),
            (t, _, buf) =>
            {
                Array.Clear(buf.Re);
                Array.Clear(buf.Im);
                int start = t * hop - half;
                for (int i = 0; i < Win; i++)
                {
                    int k = start + i;
                    if (k >= 0 && k < yHarm.Length)
                        buf.Re[i] = yHarm[k] * window[i];
                }
                Fft.Forward(buf.Re, buf.Im);
                for (int f = 0; f < buf.Mag.Length; f++)
                    buf.Mag[f] = Math.Sqrt(buf.Re[f] * buf.Re[f] + buf.Im[f] * buf.Im[f]);

                chroma[t] = ChromaRow(buf.Mag, binHz);
                (cands[t], frameMax[t]) = SalienceCands(buf.Mag, binHz, buf.Sal);
                return buf;
            },
            _ => { });

        return new FrameFeatures
        {
            Chroma = chroma,
            Cands = cands.Select(c => c.Select(x => (x.Item1, x.Item2)).ToArray()).ToArray(),
            FrameMax = frameMax,
            FrameDur = (double)hop / sr,
        };
    }

    /// <summary>ゼロパディング済みスペクトルの線形補間振幅。</summary>
    static double InterpMag(double[] mag, double binHz, double freq)
    {
        double x = freq / binHz;
        int i = (int)x;
        if (i < 0 || i + 1 >= mag.Length) return 0;
        double fr = x - i;
        return mag[i] * (1 - fr) + mag[i + 1] * fr;
    }

    /// <summary>E2〜B6 の各半音のエネルギーをピッチクラスに畳む(±1/6半音の最大)。</summary>
    static double[] ChromaRow(double[] mag, double binHz)
    {
        var row = new double[12];
        for (int m = 40; m <= 95; m++)
        {
            double e = 0;
            for (int k = -1; k <= 1; k++)
            {
                double f = MusicNames.MidiToHz(m + k / 6.0);
                e = Math.Max(e, InterpMag(mag, binHz, f));
            }
            row[m % 12] += e;
        }
        return row;
    }

    /// <summary>倍音サリエンス(h=1..4)の極大から候補ピッチ(上位5・25%以上)を取る。</summary>
    static ((double, double)[] Cands, double Max) SalienceCands(
        double[] mag, double binHz, double[] sal)
    {
        int n = sal.Length;
        for (int i = 0; i < n; i++)
        {
            double f0 = MusicNames.MidiToHz(GridLo + i * GridStep);
            double s = 0;
            for (int h = 0; h < HarmWeights.Length; h++)
                s += HarmWeights[h] * InterpMag(mag, binHz, f0 * (h + 1));
            sal[i] = s;
        }
        double fm = 0;
        for (int i = 0; i < n; i++) if (sal[i] > fm) fm = sal[i];
        if (fm <= 0) return ([], 0);

        var peaks = new List<(double Midi, double Sal)>();
        for (int i = 1; i < n - 1; i++)
        {
            if (sal[i] > sal[i - 1] && sal[i] >= sal[i + 1] && sal[i] >= 0.25 * fm)
                peaks.Add((GridLo + i * GridStep, sal[i]));
        }
        return (peaks.OrderByDescending(p => p.Sal).Take(5).ToArray(), fm);
    }
}
