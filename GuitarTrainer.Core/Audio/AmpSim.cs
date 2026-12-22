namespace GuitarTrainer.Core.Audio;

public enum AmpPreset { Off, Clean, Crunch, Metal, Lead }

/// <summary>
/// 自前DSPのアンプシミュレーター(モノラル)。
/// 構成: ノイズゲート → プリHPF → 歪み(tanh 1〜2段) → 3バンドEQ →
///       キャビネットLPF → ディレイ → レベル+ソフトリミッタ
/// </summary>
public sealed class AmpSim
{
    readonly object _sync = new();
    int _sr = 48000;
    AmpPreset _preset = AmpPreset.Off;

    readonly Biquad _hpPre = new(), _dc = new();
    readonly Biquad _low = new(), _mid = new(), _high = new();
    readonly Biquad _cab1 = new(), _cab2 = new();
    float[] _delay = [];
    int _delayPos;

    // プリセットパラメータ
    double _gateThr, _gateRel;
    double _pre1, _pre2;      // _pre2 <= 0 なら1段
    double _bias;
    double _delayMix, _delayFb;
    double _level;
    double _gateEnv;

    public AmpPreset Preset
    {
        get => _preset;
        set
        {
            lock (_sync)
            {
                _preset = value;
                Apply();
            }
        }
    }

    public void Configure(int sampleRate)
    {
        lock (_sync)
        {
            _sr = sampleRate;
            Apply();
        }
    }

    void Apply()
    {
        int sr = _sr;
        _gateEnv = 0;
        _gateRel = Math.Exp(-1.0 / (0.12 * sr));
        _dc.Highpass(sr, 25);
        _delayPos = 0;
        foreach (var b in (Biquad[])[_hpPre, _dc, _low, _mid, _high, _cab1, _cab2])
            b.Reset();

        switch (_preset)
        {
            case AmpPreset.Clean:
                _gateThr = 0.0005;
                _hpPre.Highpass(sr, 70);
                _pre1 = 1.0; _pre2 = 0; _bias = 0;    // ほぼ素通し+ピークの丸みだけ
                _low.LowShelf(sr, 140, +2);
                _mid.Peaking(sr, 800, 0, 0.9);
                _high.HighShelf(sr, 3000, +2.5);
                _cab1.Lowpass(sr, 7000, 0.8);
                _cab2.Lowpass(sr, 10000, 0.7);
                _delayMix = 0; _delayFb = 0;
                _level = 0.9;
                break;
            case AmpPreset.Crunch:
                _gateThr = 0.001;
                _hpPre.Highpass(sr, 85);
                _pre1 = 4.5; _pre2 = 0; _bias = 0.02;
                _low.LowShelf(sr, 120, +2);
                _mid.Peaking(sr, 750, +1.5, 0.8);
                _high.HighShelf(sr, 3200, +1.5);
                _cab1.Lowpass(sr, 5500, 0.9);
                _cab2.Lowpass(sr, 7500, 0.7);
                _delayMix = 0; _delayFb = 0;
                _level = 0.42;
                break;
            case AmpPreset.Metal:
                _gateThr = 0.0035;
                _hpPre.Highpass(sr, 110);     // 刻みがモコらないように低域を締める
                _pre1 = 18; _pre2 = 14; _bias = 0.08;
                _low.LowShelf(sr, 110, +4);
                _mid.Peaking(sr, 650, -8, 0.7);   // ミッドスクープ
                _high.HighShelf(sr, 3500, +3);
                _cab1.Lowpass(sr, 5000, 1.0);
                _cab2.Lowpass(sr, 6500, 0.8);
                _delayMix = 0; _delayFb = 0;
                _level = 0.30;
                break;
            case AmpPreset.Lead:
                _gateThr = 0.002;
                _hpPre.Highpass(sr, 95);
                _pre1 = 12; _pre2 = 0; _bias = 0.04;
                _low.LowShelf(sr, 130, +1.5);
                _mid.Peaking(sr, 900, +3, 0.8);
                _high.HighShelf(sr, 3000, +1);
                _cab1.Lowpass(sr, 5200, 0.9);
                _cab2.Lowpass(sr, 7000, 0.7);
                _delayMix = 0.24; _delayFb = 0.35;
                _level = 0.4;
                break;
            default:
                _delayMix = 0; _delayFb = 0;
                _level = 1;
                break;
        }
        int dlen = Math.Max(1, (int)(0.33 * sr));   // 330ms
        if (_delay.Length != dlen) _delay = new float[dlen];
        Array.Clear(_delay);
    }

    /// <summary>in-place 処理。Off のときは素通し。</summary>
    public void Process(float[] buf, int count)
    {
        lock (_sync)
        {
            if (_preset == AmpPreset.Off) return;
            for (int i = 0; i < count; i++)
            {
                double x = buf[i];

                // ノイズゲート(下方向エキスパンダ)
                double ax = Math.Abs(x);
                _gateEnv = ax > _gateEnv ? ax : _gateEnv * _gateRel;
                double g = _gateEnv >= _gateThr ? 1.0
                    : (_gateEnv / _gateThr) * (_gateEnv / _gateThr);
                x *= g;

                x = _hpPre.Process((float)x);
                x = Math.Tanh(_pre1 * x + _bias);
                if (_pre2 > 0)
                {
                    x = _dc.Process((float)x);
                    x = Math.Tanh(_pre2 * x + _bias * 0.5);
                }
                x = _low.Process((float)x);
                x = _mid.Process((float)x);
                x = _high.Process((float)x);
                x = _cab1.Process((float)x);
                x = _cab2.Process((float)x);

                if (_delayMix > 0)
                {
                    float d = _delay[_delayPos];
                    _delay[_delayPos] = (float)(x + d * _delayFb);
                    if (++_delayPos >= _delay.Length) _delayPos = 0;
                    x += d * _delayMix;
                }

                buf[i] = (float)Math.Tanh(x * _level * 1.2);   // ソフトリミッタ込み
            }
        }
    }
}

/// <summary>RBJ クックブックのバイクアッド(transposed direct form II)。</summary>
public sealed class Biquad
{
    double _b0 = 1, _b1, _b2, _a1, _a2, _z1, _z2;

    public void Reset()
    {
        _z1 = _z2 = 0;
    }

    public float Process(float x) => (float)Run(x);

    public double Run(double x)
    {
        double y = _b0 * x + _z1;
        _z1 = _b1 * x - _a1 * y + _z2;
        _z2 = _b2 * x - _a2 * y;
        return y;
    }

    void Set(double b0, double b1, double b2, double a0, double a1, double a2)
    {
        _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0;
        _a1 = a1 / a0; _a2 = a2 / a0;   // 状態は消さない(つまみを回している間も音を途切れさせない)
    }

    /// <summary>アナログ回路の伝達関数 (b0+b1·s+b2·s²)/(a0+a1·s+a2·s²) を双一次変換で写す。2 次専用。</summary>
    public void Analog(double fs, double b0, double b1, double b2, double a0, double a1, double a2)
    {
        double k = 2 * fs, k2 = k * k;
        Set(b0 + b1 * k + b2 * k2, 2 * (b0 - b2 * k2), b0 - b1 * k + b2 * k2,
            a0 + a1 * k + a2 * k2, 2 * (a0 - a2 * k2), a0 - a1 * k + a2 * k2);
    }

    /// <summary>1 + (gain-1)·BP(fc, q)。ジャイレーター EQ の山。gain&lt;1 は逆特性の谷。</summary>
    public void Resonance(double fs, double fc, double q, double gain)
    {
        double w = 2 * fs * Math.Tan(Math.PI * fc / fs), g = Math.Max(gain, 1), c = Math.Max(1 / gain, 1);
        Analog(fs, w * w, w / q * g, 1, w * w, w / q * c, 1);
    }

    public void Lowpass(int sr, double fc, double q = 0.707)
    {
        double w = 2 * Math.PI * fc / sr, c = Math.Cos(w), a = Math.Sin(w) / (2 * q);
        Set((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + a, -2 * c, 1 - a);
    }

    public void Highpass(int sr, double fc, double q = 0.707)
    {
        double w = 2 * Math.PI * fc / sr, c = Math.Cos(w), a = Math.Sin(w) / (2 * q);
        Set((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + a, -2 * c, 1 - a);
    }

    public void Peaking(int sr, double fc, double gainDb, double q)
    {
        double A = Math.Pow(10, gainDb / 40);
        double w = 2 * Math.PI * fc / sr, c = Math.Cos(w), a = Math.Sin(w) / (2 * q);
        Set(1 + a * A, -2 * c, 1 - a * A, 1 + a / A, -2 * c, 1 - a / A);
    }

    public void LowShelf(int sr, double fc, double gainDb)
    {
        double A = Math.Pow(10, gainDb / 40);
        double w = 2 * Math.PI * fc / sr, c = Math.Cos(w), s = Math.Sin(w);
        double a = s / 2 * Math.Sqrt(2);   // S=1
        double sq = 2 * Math.Sqrt(A) * a;
        Set(A * ((A + 1) - (A - 1) * c + sq), 2 * A * ((A - 1) - (A + 1) * c),
            A * ((A + 1) - (A - 1) * c - sq),
            (A + 1) + (A - 1) * c + sq, -2 * ((A - 1) + (A + 1) * c),
            (A + 1) + (A - 1) * c - sq);
    }

    public void HighShelf(int sr, double fc, double gainDb)
    {
        double A = Math.Pow(10, gainDb / 40);
        double w = 2 * Math.PI * fc / sr, c = Math.Cos(w), s = Math.Sin(w);
        double a = s / 2 * Math.Sqrt(2);
        double sq = 2 * Math.Sqrt(A) * a;
        Set(A * ((A + 1) + (A - 1) * c + sq), -2 * A * ((A - 1) + (A + 1) * c),
            A * ((A + 1) + (A - 1) * c - sq),
            (A + 1) - (A - 1) * c + sq, 2 * ((A - 1) - (A + 1) * c),
            (A + 1) - (A - 1) * c - sq);
    }
}
