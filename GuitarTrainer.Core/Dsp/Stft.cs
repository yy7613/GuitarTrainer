namespace GuitarTrainer.Core.Dsp;

/// <summary>短時間フーリエ変換(Hann 窓・中央寄せ・任意ゼロパディング)。</summary>
public sealed class Spectrogram
{
    public required double[][] Re;   // [frame][bin] bin は 0..NFft/2
    public required double[][] Im;
    public required int Win;
    public required int Hop;
    public required int NFft;
    public required int Sr;

    public int Frames => Re.Length;
    public int Bins => NFft / 2 + 1;
    public double BinHz => (double)Sr / NFft;
    public double FrameTime(int t) => (double)(t * Hop) / Sr;

    public double[][] Magnitude()
    {
        var m = new double[Frames][];
        for (int t = 0; t < Frames; t++)
        {
            m[t] = new double[Bins];
            for (int f = 0; f < Bins; f++)
                m[t][f] = Math.Sqrt(Re[t][f] * Re[t][f] + Im[t][f] * Im[t][f]);
        }
        return m;
    }
}

public static class Stft
{
    public static double[] Hann(int n)
    {
        var w = new double[n];
        for (int i = 0; i < n; i++)
            w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        return w;
    }

    /// <summary>中央寄せ STFT。nfft >= win ならゼロパディング(周波数補間用)。</summary>
    public static Spectrogram Compute(float[] y, int sr, int win, int hop, int nfft)
    {
        var window = Hann(win);
        int half = win / 2;
        int frames = Math.Max(1, (y.Length + 2 * half - win) / hop + 1);
        int bins = nfft / 2 + 1;
        var re = new double[frames][];
        var im = new double[frames][];
        var bufR = new double[nfft];
        var bufI = new double[nfft];

        for (int t = 0; t < frames; t++)
        {
            Array.Clear(bufR);
            Array.Clear(bufI);
            int start = t * hop - half;
            for (int i = 0; i < win; i++)
            {
                int k = start + i;
                if (k >= 0 && k < y.Length)
                    bufR[i] = y[k] * window[i];
            }
            Fft.Forward(bufR, bufI);
            re[t] = new double[bins];
            im[t] = new double[bins];
            Array.Copy(bufR, re[t], bins);
            Array.Copy(bufI, im[t], bins);
        }
        return new Spectrogram { Re = re, Im = im, Win = win, Hop = hop, NFft = nfft, Sr = sr };
    }

    /// <summary>逆 STFT(overlap-add、窓二乗和で正規化)。nfft == win のみ対応。</summary>
    public static float[] Inverse(Spectrogram s, int length)
    {
        if (s.NFft != s.Win)
            throw new ArgumentException("ISTFT は nfft == win のみ対応");
        int win = s.Win, hop = s.Hop, half = win / 2;
        var window = Hann(win);
        var acc = new double[length + win * 2];
        var wsum = new double[length + win * 2];
        var bufR = new double[win];
        var bufI = new double[win];

        for (int t = 0; t < s.Frames; t++)
        {
            // 片側スペクトルから共役対称に復元
            Array.Clear(bufR);
            Array.Clear(bufI);
            for (int f = 0; f < s.Bins; f++)
            {
                bufR[f] = s.Re[t][f];
                bufI[f] = s.Im[t][f];
            }
            for (int f = 1; f < win / 2; f++)
            {
                bufR[win - f] = bufR[f];
                bufI[win - f] = -bufI[f];
            }
            Fft.Inverse(bufR, bufI);

            int start = t * hop - half + win; // acc 側は win だけ前にオフセット
            for (int i = 0; i < win; i++)
            {
                acc[start + i] += bufR[i] * window[i];
                wsum[start + i] += window[i] * window[i];
            }
        }

        var outp = new float[length];
        for (int i = 0; i < length; i++)
        {
            double w = wsum[i + win];
            outp[i] = (float)(w > 1e-9 ? acc[i + win] / w : 0.0);
        }
        return outp;
    }
}
