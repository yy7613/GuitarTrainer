namespace GuitarTrainer.Core.Analysis;

/// <summary>スペクトルフラックス+自己相関テンポ推定+Ellis 法 DP のビートトラッカー。</summary>
public static class BeatTracker
{
    public static (double Tempo, double[] BeatTimes) Track(double[][] mag, int sr, int hop)
    {
        int T = mag.Length;
        if (T < 8) return (120.0, []);
        int F = mag[0].Length;
        double frameDur = (double)hop / sr;

        // オンセット包絡: 対数圧縮スペクトルの正のフラックス
        var onset = new double[T];
        for (int t = 1; t < T; t++)
        {
            double s = 0;
            var cur = mag[t];
            var prev = mag[t - 1];
            for (int f = 0; f < F; f++)
            {
                double d = Math.Log(1 + 100 * cur[f]) - Math.Log(1 + 100 * prev[f]);
                if (d > 0) s += d;
            }
            onset[t] = s;
        }
        double mean = onset.Average();
        double std = Math.Sqrt(onset.Select(x => (x - mean) * (x - mean)).Average());
        if (std < 1e-9) return (120.0, []);   // ほぼ無音・定常 → 拍なし
        for (int t = 0; t < T; t++) onset[t] = Math.Max(0, (onset[t] - mean) / std);

        // テンポ: 自己相関 × 対数正規プライア(120BPM 中心、σ=1oct)
        int minLag = Math.Max(1, (int)(60.0 / 240 / frameDur));
        int maxLag = Math.Min(T - 1, (int)(60.0 / 40 / frameDur));
        if (maxLag <= minLag) return (120.0, []);
        double bestScore = double.MinValue;
        int bestLag = minLag;
        for (int lag = minLag; lag <= maxLag; lag++)
        {
            double ac = 0;
            for (int t = lag; t < T; t++) ac += onset[t] * onset[t - lag];
            ac /= T - lag;
            double prior = Math.Exp(-0.5 * Math.Pow(Math.Log2(lag * frameDur / 0.5), 2));
            if (ac * prior > bestScore) { bestScore = ac * prior; bestLag = lag; }
        }
        double period = bestLag;
        double tempo = 60.0 / (period * frameDur);

        // Ellis 2007 の動的計画法を用いる。
        const double tightness = 100.0;
        var cum = new double[T];
        var back = new int[T];
        for (int t = 0; t < T; t++)
        {
            int lo = t - (int)Math.Round(2 * period);
            int hi = t - (int)Math.Round(period / 2);
            double best = 0;
            int bi = -1;
            for (int p = Math.Max(0, lo); p <= hi; p++)
            {
                double tx = -tightness * Math.Pow(Math.Log((t - p) / period), 2);
                double sc = cum[p] + tx;
                if (bi < 0 || sc > best) { best = sc; bi = p; }
            }
            back[t] = best > 0 ? bi : -1;
            cum[t] = onset[t] + Math.Max(best, 0);
        }

        // 末尾付近のスコア最大点から逆にたどる
        int tail = T - 1;
        double thr = Median(cum.Where(c => c > 0).ToArray()) * 0.5;
        for (int t = T - 1; t >= Math.Max(0, T - 1 - (int)period); t--)
            if (cum[t] > cum[tail]) tail = t;
        if (cum[tail] < thr) return (tempo, []);

        var beats = new List<int>();
        for (int t = tail; t >= 0; t = back[t])
        {
            beats.Add(t);
            if (back[t] < 0) break;
        }
        beats.Reverse();
        return (tempo, beats.Select(b => b * frameDur).ToArray());
    }

    static double Median(double[] a)
    {
        if (a.Length == 0) return 0;
        var s = (double[])a.Clone();
        Array.Sort(s);
        return s.Length % 2 == 1 ? s[s.Length / 2]
                                 : 0.5 * (s[s.Length / 2 - 1] + s[s.Length / 2]);
    }
}
