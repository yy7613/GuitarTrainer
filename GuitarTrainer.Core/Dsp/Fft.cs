namespace GuitarTrainer.Core.Dsp;

/// <summary>反復型 radix-2 FFT(長さは2の冪)。</summary>
public static class Fft
{
    public static void Forward(double[] re, double[] im) => Transform(re, im, false);

    public static void Inverse(double[] re, double[] im)
    {
        Transform(re, im, true);
        int n = re.Length;
        for (int i = 0; i < n; i++) { re[i] /= n; im[i] /= n; }
    }

    static void Transform(double[] re, double[] im, bool inverse)
    {
        int n = re.Length;
        if (n != im.Length || (n & (n - 1)) != 0)
            throw new ArgumentException("FFT長は2の冪である必要があります");

        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = 2 * Math.PI / len * (inverse ? 1 : -1);
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                int half = len >> 1;
                for (int k = 0; k < half; k++)
                {
                    int a = i + k, b = i + k + half;
                    double vr = re[b] * cr - im[b] * ci;
                    double vi = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - vr; im[b] = im[a] - vi;
                    re[a] += vr; im[a] += vi;
                    double nr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = nr;
                }
            }
        }
    }
}
