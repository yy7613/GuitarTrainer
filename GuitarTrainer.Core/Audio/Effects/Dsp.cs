namespace GuitarTrainer.Core.Audio.Effects;

/// <summary>1 次の RC フィルター(双一次変換)。LP と HP を同じ状態から取り出せる。</summary>
public sealed class Rc
{
    double _g, _s;
    public void Set(double fs, double fc)
    {
        double t = Math.Tan(Math.PI * Math.Min(fc, 0.49 * fs) / fs);
        _g = t / (1 + t);
    }
    public void Reset() => _s = 0;
    public double Lp(double x)
    {
        double v = (x - _s) * _g, y = v + _s;
        _s = y + v;
        return y;
    }
    public double Hp(double x) => x - Lp(x);
    /// <summary>1 次オールパス。fc で位相が 90° 回る。</summary>
    public double Ap(double x) => 2 * Lp(x) - x;
}

/// <summary>
/// 抵抗・コンデンサ・逆並列ダイオードが並んだ節点。v/R + C·dv/dt + Id(v) = i を毎サンプル解く。
/// オペアンプの帰還に入るソフトクリップ(TS / SD 系)も、出力とグランドの間に入る
/// ハードクリップ(DS / RAT 系)も、式の形はこれ 1 つで表せる。
/// </summary>
public sealed class DiodeNode
{
    // 1N4148 / 1N914 の SPICE モデル
    const double Is = 2.52e-9, NVt = 1.752 * 0.02585;
    double _v, _g, _c, _nPos = NVt, _nNeg = NVt;

    /// <param name="pos">正側に直列に並ぶダイオードの数(2 なら閾値が倍)。</param>
    public void Set(double fs, double r, double c, int pos = 1, int neg = 1)
    {
        _g = 1 / r;
        _c = c * fs;
        (_nPos, _nNeg) = (NVt * pos, NVt * neg);
    }

    public void Reset() => _v = 0;

    public double Solve(double i)
    {
        double rhs = i + _c * _v, v = _v, k = _g + _c;
        for (int n = 0; n < 40; n++)
        {
            double p = Is * Math.Exp(v / _nPos), m = Is * Math.Exp(-v / _nNeg);
            double d = (k * v + p - m - rhs) / (k + p / _nPos + m / _nNeg);
            // 指数関数を飛び越えて発散しないよう、1 回の移動量を抑える
            d = Math.Clamp(d, -3 * NVt, 3 * NVt);
            v -= d;
            if (Math.Abs(d) < 1e-7) break;
        }
        return _v = v;
    }
}

/// <summary>4 倍オーバーサンプリング。歪みで生まれた高い倍音が、折り返して濁るのを防ぐ。</summary>
public sealed class Oversampler4
{
    /// <summary>2 系統のオールパスで作る半帯域フィルター(阻止域 約 -100dB)。</summary>
    sealed class HalfBand
    {
        static readonly double[] A =
            [0.036681502163648017, 0.2746317593794541, 0.56109896978791948, 0.769741833862266, 0.8922608180038789, 0.962094548378084];
        static readonly double[] B =
            [0.13654762463195771, 0.42313861743656667, 0.6775400499741616, 0.839889624849638, 0.9315419599631839, 0.9878163707328971];
        readonly double[] _za = new double[7], _zb = new double[7];

        static double Chain(double[] c, double[] z, double x)
        {
            // z[k] は k 段目の入力の 1 つ前の値。k 段目の出力の前の値は z[k+1]
            for (int k = 0; k < 6; k++)
            {
                double y = c[k] * (x - z[k + 1]) + z[k];
                z[k] = x;
                x = y;
            }
            z[6] = x;
            return x;
        }

        public void Up(double x, out double a, out double b) => (a, b) = (Chain(A, _za, x), Chain(B, _zb, x));
        public double Down(double a, double b) => 0.5 * (Chain(B, _zb, a) + Chain(A, _za, b));
        public void Reset() { Array.Clear(_za); Array.Clear(_zb); }
    }

    readonly HalfBand _u1 = new(), _u2 = new(), _d1 = new(), _d2 = new();

    public void Reset() { _u1.Reset(); _u2.Reset(); _d1.Reset(); _d2.Reset(); }

    public double Run(double x, Func<double, double> f)
    {
        _u1.Up(x, out double p, out double q);
        _u2.Up(p, out double p1, out double p2);
        double a = _d2.Down(f(p1), f(p2));
        _u2.Up(q, out double q1, out double q2);
        double b = _d2.Down(f(q1), f(q2));
        return _d1.Down(a, b);
    }
}

/// <summary>可変ディレイ。読み出し位置の端数は 3 次補間(揺らしても高域が荒れにくい)。</summary>
public sealed class DelayLine
{
    float[] _b = new float[4];
    int _w;

    public void Resize(int samples)
    {
        int n = 4;
        while (n < samples + 8) n <<= 1;
        if (_b.Length != n) _b = new float[n];
        Clear();
    }

    public void Clear() => Array.Clear(_b);

    public void Write(double x)
    {
        _b[_w] = Math.Abs(x) < 1e-15 ? 0f : (float)x;   // 非正規化数で急に重くなるのを防ぐ
        _w = (_w + 1) & (_b.Length - 1);
    }

    /// <summary>Write より前に呼ぶ。d サンプル前の値(d ≥ 2)。</summary>
    public double Read(double d)
    {
        d = Math.Clamp(d, 2, _b.Length - 4);
        int i = (int)d, m = _b.Length - 1;
        double t = d - i;
        double y0 = _b[(_w - i + 1) & m], y1 = _b[(_w - i) & m], y2 = _b[(_w - i - 1) & m], y3 = _b[(_w - i - 2) & m];
        double c1 = 0.5 * (y2 - y0), c2 = y0 - 2.5 * y1 + 2 * y2 - 0.5 * y3, c3 = 0.5 * (y3 - y0) + 1.5 * (y1 - y2);
        return ((c3 * t + c2) * t + c1) * t + y1;
    }
}

/// <summary>三角波 LFO(-1〜1)。</summary>
public sealed class TriangleLfo
{
    double _p, _d;
    public void Set(double fs, double hz) => _d = hz / fs;
    public void Reset() => _p = 0;
    public double Next()
    {
        _p += _d;
        if (_p >= 1) _p -= 1;
        return _p < 0.25 ? 4 * _p : _p < 0.75 ? 2 - 4 * _p : 4 * _p - 4;
    }
}
