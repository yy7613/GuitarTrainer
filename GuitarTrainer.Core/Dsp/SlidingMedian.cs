namespace GuitarTrainer.Core.Dsp;

/// <summary>ソート済みバッファを維持する O(w) スライディング中央値。HPSS 用。</summary>
public static class SlidingMedian
{
    /// <summary>src の各位置 i について窓 [i-half, i+half](端はクリップ)の中央値を dst に書く。</summary>
    public static void Filter(double[] src, double[] dst, int width, double[] work)
    {
        int n = src.Length;
        int half = width / 2;
        if (n == 0) return;

        // 初期窓 [0, half]
        int lo = 0, hi = Math.Min(n - 1, half);
        int count = hi - lo + 1;
        Array.Copy(src, lo, work, 0, count);
        Array.Sort(work, 0, count);

        for (int i = 0; i < n; i++)
        {
            dst[i] = count % 2 == 1 ? work[count / 2]
                                    : 0.5 * (work[count / 2 - 1] + work[count / 2]);
            // 窓を1つ進める
            int nlo = Math.Max(0, i + 1 - half);
            int nhi = Math.Min(n - 1, i + 1 + half);
            if (nlo > lo)
            {
                int idx = Array.BinarySearch(work, 0, count, src[lo]);
                Array.Copy(work, idx + 1, work, idx, count - idx - 1);
                count--;
                lo = nlo;
            }
            if (nhi > hi)
            {
                hi = nhi;
                int idx = Array.BinarySearch(work, 0, count, src[hi]);
                if (idx < 0) idx = ~idx;
                Array.Copy(work, idx, work, idx + 1, count - idx);
                work[idx] = src[hi];
                count++;
            }
        }
    }
}
