using GuitarTrainer.Core.Dsp;

namespace GuitarTrainer.Core.Analysis;

/// <summary>コード推定用のフレームごとのクロマ。</summary>
public sealed class FrameFeatures
{
    public required double[][] Chroma;    // T × 12
    public required double[][] Bass;      // T × 12  低音(E1〜D3)だけのクロマ。ルートの手がかり
    public required double FrameDur;      // 秒/フレーム
}

/// <summary>
/// ハーモニック成分の 4096 窓 STFT(16384 ゼロパディング)から、フレームごとのクロマを
/// ストリーミングで計算する。スペクトル全体は保持しない(メモリ対策)。
/// </summary>
public static class HarmonicFeatures
{
    const int Win = 4096;
    const int NFft = 16384;

    public static FrameFeatures Compute(float[] yHarm, int sr, int hop, double tuningCents = 0)
    {
        int half = Win / 2;
        int frames = Math.Max(1, (yHarm.Length + 2 * half - Win) / hop + 1);
        double binHz = (double)sr / NFft;
        var window = Stft.Hann(Win);
        var chroma = new double[frames][];
        var bass = new double[frames][];

        Parallel.For(0, frames,
            () => (Re: new double[NFft], Im: new double[NFft], Mag: new double[NFft / 2 + 1]),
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
                chroma[t] = ChromaRow(buf.Mag, binHz, tuningCents / 100);
                bass[t] = BassRow(buf.Mag, binHz, tuningCents / 100);
                return buf;
            },
            _ => { });

        return new FrameFeatures { Chroma = chroma, Bass = bass, FrameDur = (double)hop / sr };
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
    static double[] ChromaRow(double[] mag, double binHz, double tuning)
    {
        var row = new double[12];
        for (int m = 40; m <= 95; m++)
        {
            double e = 0;
            for (int k = -1; k <= 1; k++)
                e = Math.Max(e, InterpMag(mag, binHz, MusicNames.MidiToHz(m + tuning + k / 6.0)));
            // 歌・リードの音域は伴奏より目立つので軽くする(コードを引っ張らないように)
            row[m % 12] += e * Math.Clamp(1 - (m - 64) / 28.0, 0.25, 1);
        }
        return row;
    }

    static double[] BassRow(double[] mag, double binHz, double tuning)
    {
        var row = new double[12];
        for (int m = 28; m <= 50; m++)
        {
            double f = MusicNames.MidiToHz(m + tuning);
            row[m % 12] += InterpMag(mag, binHz, f) + 0.5 * InterpMag(mag, binHz, 2 * f);
        }
        return row;
    }
}
