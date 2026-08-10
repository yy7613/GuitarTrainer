namespace GuitarTrainer.Core.Audio;

/// <summary>MPM(McLeod Pitch Method / NSDF)の単音ピッチ検出。ギターのリアルタイム入力用。</summary>
public sealed class PitchDetectorMpm(int sampleRate, int frameSize = 2048,
                                     bool octaveCorrection = true)
{
    public const double MinF0 = 70;     // ドロップD余裕込み
    public const double MaxF0 = 1200;

    readonly double[] _nsdf = new double[frameSize];

    public (double F0, double Clarity, double Rms) Detect(ReadOnlySpan<float> frame)
    {
        int n = Math.Min(frameSize, frame.Length);
        double sum2 = 0;
        for (int i = 0; i < n; i++) sum2 += (double)frame[i] * frame[i];
        double rms = Math.Sqrt(sum2 / n);
        if (rms < 0.004) return (0, 0, rms);   // ノイズゲート

        int minLag = Math.Max(2, (int)(sampleRate / MaxF0));
        int maxLag = Math.Min(n - 2, (int)Math.Ceiling(sampleRate / MinF0));
        if (maxLag <= minLag) return (0, 0, rms);

        for (int tau = minLag; tau <= maxLag; tau++)
        {
            double ac = 0, m = 0;
            for (int i = 0; i < n - tau; i++)
            {
                double a = frame[i], b = frame[i + tau];
                ac += a * b;
                m += a * a + b * b;
            }
            _nsdf[tau] = m > 0 ? 2 * ac / m : 0;
        }

        // 最初の負区間の後の極大のうち、最大値の90%を超える最初のものを採用
        int start = minLag;
        while (start <= maxLag && _nsdf[start] > 0) start++;
        double globalMax = 0;
        for (int t = start; t <= maxLag; t++) if (_nsdf[t] > globalMax) globalMax = _nsdf[t];
        if (globalMax < 0.5) return (0, globalMax, rms);

        int pick = -1;
        double th = 0.9 * globalMax;
        for (int t = start + 1; t < maxLag; t++)
        {
            if (_nsdf[t] >= th && _nsdf[t] >= _nsdf[t - 1] && _nsdf[t] >= _nsdf[t + 1])
            {
                pick = t;
                break;
            }
        }
        if (pick < 0) return (0, globalMax, rms);

        // E4基準のオクターブ方針: 半分のラグ(=1オクターブ上)にもほぼ同等の
        // 周期性があるなら常に高い方を採る。開放弦の共鳴などで長いラグ側に
        // 引っ張られる「低オクターブ化」を防ぐ(判定は音名ベースなので
        // 高め読みは無害)。クリーンな単音は半周期の相関が低いので上がらない
        // (撥弦 selftest で担保)。下方向への補正は行わない。
        if (octaveCorrection)
        {
            for (int iter = 0; iter < 3; iter++)
            {
                int half = pick / 2;
                if (half < minLag + 2) break;
                int best = half;
                for (int t = Math.Max(minLag, half - 3); t <= Math.Min(maxLag, half + 3); t++)
                    if (_nsdf[t] > _nsdf[best]) best = t;
                if (_nsdf[best] < 0.82 * _nsdf[pick]) break;
                pick = best;
            }
        }

        // 放物線補間でラグを小数精度に
        double a1 = _nsdf[pick - 1], b1 = _nsdf[pick], c1 = _nsdf[pick + 1];
        double denom = a1 - 2 * b1 + c1;
        double shift = denom != 0 ? Math.Clamp(0.5 * (a1 - c1) / denom, -0.5, 0.5) : 0;
        return (sampleRate / (pick + shift), b1, rms);
    }

    /// <summary>単一周波数のスペクトル振幅(Goertzel)。診断用。</summary>
    public static double Goertzel(ReadOnlySpan<float> x, int n, double freq, int sampleRate)
    {
        double c = 2 * Math.Cos(2 * Math.PI * freq / sampleRate);
        double s1 = 0, s2 = 0;
        for (int i = 0; i < n; i++)
        {
            double s0 = x[i] + c * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        return Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - c * s1 * s2));
    }
}
