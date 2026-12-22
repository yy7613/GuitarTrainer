using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Dsp;

namespace GuitarTrainer.Core.Audio;

/// <summary>入力信号のクロマベクトル(12次元・L2正規化)。コード練習の判定用。</summary>
public static class LiveChroma
{
    public const int FrameSize = 8192;

    /// <summary>直近 8192 サンプルからクロマを計算。エネルギー不足なら null。</summary>
    public static double[]? Compute(float[] frame, int sampleRate)
    {
        int n = Math.Min(FrameSize, frame.Length);
        var re = new double[FrameSize];
        var im = new double[FrameSize];
        for (int i = 0; i < n; i++)
            re[i] = frame[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n));
        Fft.Forward(re, im);

        double binHz = (double)sampleRate / FrameSize;
        var chroma = new double[12];
        double energy = 0;
        int lo = Math.Max(1, (int)Math.Ceiling(75 / binHz));
        for (int i = lo; i * binHz < 1100; i++)
        {
            double mag = Math.Sqrt(re[i] * re[i] + im[i] * im[i]);
            int pc = (((int)Math.Round(12 * Math.Log2(i * binHz / 440.0)) + 69) % 12 + 12) % 12;
            chroma[pc] += mag;
            energy += mag;
        }
        if (energy < 1e-6) return null;
        double norm = Math.Sqrt(chroma.Sum(x => x * x));
        if (norm < 1e-12) return null;
        for (int i = 0; i < 12; i++) chroma[i] /= norm;
        return chroma;
    }

    /// <summary>コードテンプレート(構成音、L2正規化)。</summary>
    public static double[] Template(int rootPc, string quality)
    {
        var v = new double[12];
        foreach (int i in ChordShapes.Tones(quality))
            v[(rootPc + i) % 12] = i == 0 ? 1 : i > 7 ? 0.6 : 0.9;
        double n = Math.Sqrt(v.Sum(x => x * x));
        for (int i = 0; i < 12; i++) v[i] /= n;
        return v;
    }

    public static double CosSim(double[] a, double[] b)
    {
        double s = 0;
        for (int i = 0; i < 12; i++) s += a[i] * b[i];
        return s;
    }
}
