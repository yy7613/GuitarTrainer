namespace GuitarTrainer.Core.Dsp;

/// <summary>中央値フィルタ法の HPSS(ハーモニック/パーカッシブ分離)。</summary>
public static class Hpss
{
    /// <summary>
    /// 振幅スペクトログラム(frame×bin)からハーモニック側ソフトマスクを作り、
    /// 複素スペクトログラムに直接適用する(in-place)。
    /// </summary>
    public static void KeepHarmonic(Spectrogram s, int kernel = 17)
    {
        int T = s.Frames, F = s.Bins;
        var mag = s.Magnitude();

        // 時間方向中央値 = ハーモニック强調(bin ごと)
        var harm = new double[T][];
        for (int t = 0; t < T; t++) harm[t] = new double[F];
        var col = new double[T];
        var colOut = new double[T];
        var work = new double[kernel + 2];
        for (int f = 0; f < F; f++)
        {
            for (int t = 0; t < T; t++) col[t] = mag[t][f];
            SlidingMedian.Filter(col, colOut, kernel, work);
            for (int t = 0; t < T; t++) harm[t][f] = colOut[t];
        }

        // 周波数方向中央値 = パーカッシブ強調(frame ごと)+ ソフトマスク適用
        var perc = new double[F];
        for (int t = 0; t < T; t++)
        {
            SlidingMedian.Filter(mag[t], perc, kernel, work);
            for (int f = 0; f < F; f++)
            {
                double h2 = harm[t][f] * harm[t][f];
                double p2 = perc[f] * perc[f];
                double mask = h2 / (h2 + p2 + 1e-12);
                s.Re[t][f] *= mask;
                s.Im[t][f] *= mask;
            }
        }
    }
}
