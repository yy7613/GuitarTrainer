namespace GuitarTrainer.Core.Audio.Effects;

/// <summary>歪み系の土台。Circuit は 4 倍のサンプルレート(Fs)で呼ばれる。</summary>
public abstract class DrivePedal : MonoPedal
{
    readonly Oversampler4 _os = new();
    readonly Func<double, double> _f;
    protected double Fs => 4.0 * Sr;

    protected DrivePedal(string id, string name, string model, string color, string desc, params Knob[] knobs)
        : base(id, name, model, color, desc, knobs) => _f = Circuit;

    protected abstract double Circuit(double x);
    protected override double Tick(double x) => _os.Run(x, _f);
    protected override void Reset() => _os.Reset();

    /// <summary>9V 電池で動くオペアンプの頭打ち(±4.5V)。</summary>
    protected static double Rail(double v) => Math.Clamp(v, -4.5, 4.5);

    /// <summary>
    /// RC の LPF と HPF を 1 つのポットで混ぜるトーン回路(DS-1・Big Muff)。
    /// 節点方程式を解いた 2 次の伝達関数。k=0 で LPF 側(低音)、1 で HPF 側(高音)。
    /// </summary>
    public static void BlendTone(Biquad f, double fs, double k, double rLp, double cLp, double cHp, double rHp, double pot, double load)
    {
        double ga = 1 / Math.Max(100, pot * k), gb = 1 / Math.Max(100, pot * (1 - k)), gA = 1 / rLp, gB = 1 / rHp, gs = ga + gb + 1 / load;
        double pa = gA + ga, pb = gB + gb;
        f.Analog(fs,
            gA * ga * pb, gA * ga * cHp + cHp * gb * pa, cHp * cLp * gb,
            gs * pa * pb - ga * ga * pb - gb * gb * pa, gs * (pa * cHp + pb * cLp) - ga * ga * cHp - gb * gb * cLp, gs * cLp * cHp);
    }
}

/// <summary>
/// TS / SD 系。非反転アンプの帰還にダイオードが入る。原音に、歪んだ成分を足した形になるので芯が残る。
/// R4+C3(720Hz)より下は増幅されず、低音が濁らない。
/// </summary>
public sealed class Overdrive(bool asymmetric) : DrivePedal(
    asymmetric ? "sd" : "ts",
    asymmetric ? "スーパーオーバードライブ" : "オーバードライブ",
    asymmetric ? "BOSS SD-1 系" : "Ibanez TS808 系",
    asymmetric ? "#E3B81F" : "#3FA65A",
    asymmetric ? "左右非対称に歪み、真空管アンプらしい粘りが出る" : "中音が前に出る。ソロの持ち上げや、歪んだアンプの引き締めに",
    new Knob("DRIVE", 0.5), new Knob("TONE", 0.5), new Knob("LEVEL", 0.75))
{
    const double R4 = 4700, C3 = 0.047e-6, C4 = 51e-12;
    readonly Rc _in = new();
    readonly DiodeNode _fb = new();
    readonly Biquad _tone = new();
    double _level;

    protected override void Reset()
    {
        base.Reset();
        _in.Reset(); _fb.Reset(); _tone.Reset();
    }

    protected override void Update()
    {
        _in.Set(Fs, 1 / (2 * Math.PI * R4 * C3));
        double rf = asymmetric ? 33e3 + 1e6 * Audio(K(0)) : 51e3 + 500e3 * Audio(K(0));
        _fb.Set(Fs, rf, C4, pos: asymmetric ? 2 : 1);
        // トーン: 1k+0.22u の LPF と、220Ω+0.22u をポットで入力側/帰還側へ振り分けるアクティブ回路
        const double r7 = 1000, c5 = 0.22e-6, r8 = 220, c6 = 0.22e-6, rf2 = 1000, pot = 20e3;
        double a = Math.Clamp(K(1), 0.01, 0.99), p = pot * a * (1 - a);
        _tone.Analog(Fs,
            1, c6 * (r8 + p + rf2 * a), 0,
            1, r7 * c5 + c6 * (r8 + p) + r7 * c6 * (1 - a), r7 * c5 * c6 * (r8 + p));
        _level = 0.8 * Level(K(2));
    }

    protected override double Circuit(double x)
    {
        double i = _in.Hp(x) / R4;
        return _tone.Run(Rail(x + _fb.Solve(i))) * _level;
    }
}

/// <summary>DS-1 系。トランジスタで持ち上げ、オペアンプで増幅し、出口のダイオードで硬く切る。</summary>
public sealed class Distortion() : DrivePedal("ds", "ディストーション", "BOSS DS-1 系", "#E8762C",
    "ザクッとした硬い歪み。真ん中がへこむ独特のトーン",
    new Knob("DIST", 0.5), new Knob("TONE", 0.4), new Knob("LEVEL", 0.8))
{
    readonly Rc _hp1 = new(), _hp2 = new(), _hpG = new();
    readonly DiodeNode _clip = new();
    readonly Biquad _tone = new();
    double _gain, _level;

    protected override void Reset()
    {
        base.Reset();
        _hp1.Reset(); _hp2.Reset(); _hpG.Reset(); _clip.Reset(); _tone.Reset();
    }

    protected override void Update()
    {
        _hp1.Set(Fs, 33);
        _hp2.Set(Fs, 23);
        // 利得 1+VR1/(R13+残りの抵抗)。残りの抵抗が下がるほど低音の下限も 3→72Hz と上がる
        double vr = 100e3 * K(0), rg = 4700 + (100e3 - vr);
        _gain = vr / rg;
        _hpG.Set(Fs, 1 / (2 * Math.PI * rg * 0.47e-6));
        _clip.Set(Fs, 2200, 0.01e-6);
        BlendTone(_tone, Fs, K(1), 6800, 0.1e-6, 0.022e-6, 6800, 20e3, 100e3);
        _level = Level(K(2));
    }

    protected override double Circuit(double x)
    {
        double b = 56 * _hp1.Hp(x);                                          // トランジスタ段 35dB
        b = b > 0 ? 3.8 * Math.Tanh(b / 3.8) : 2.6 * Math.Tanh(b / 2.6);     // 電源の上下で余裕が違い、非対称につぶれる
        b = _hp2.Hp(b);
        double v = Rail(b + _gain * _hpG.Hp(b));
        return _tone.Run(_clip.Solve(v / 2200)) * _level;
    }
}

/// <summary>RAT 系。古いオペアンプ LM308 の遅さ(スルーレート)が、高音の丸い太い歪みを作る。</summary>
public sealed class Rat() : DrivePedal("rat", "ファットディストーション", "ProCo RAT 系", "#3B3F4A",
    "オーバードライブからファズ手前まで。FILTER は右へ回すほど暗い",
    new Knob("DIST", 0.5), new Knob("FILTER", 0.4), new Knob("LEVEL", 0.5))
{
    const double Gbw = 1e6, Slew = 0.3e6;      // LM308 + 30pF 補償
    const double R1 = 47, C1 = 2.2e-6, R2 = 560, C2 = 4.7e-6, Cf = 100e-12;
    readonly Rc _tone = new();
    readonly DiodeNode _clip = new();
    double _g1, _a1, _g2, _a2, _y, _yc, _alpha, _w, _max, _level;
    double _v, _m, _u1, _u2;    // 出力、反転入力、C1 と C2 の電圧

    protected override void Reset()
    {
        base.Reset();
        _tone.Reset(); _clip.Reset();
        _v = _m = _u1 = _u2 = 0;
    }

    protected override void Update()
    {
        double rd = 150e3 * Audio(K(0)) + 100, t = 1 / Fs;
        (_a1, _a2) = (t / (R1 * C1), t / (R2 * C2));
        (_g1, _g2) = (1 / (R1 * (1 + _a1)), 1 / (R2 * (1 + _a2)));
        _yc = Cf / t;
        _y = 1 / rd + _yc;
        _alpha = _y / (_y + _g1 + _g2);
        _w = 2 * Math.PI * Gbw * t;
        _max = Slew * t;
        _clip.Set(Fs, 1000, 1e-9);
        _tone.Set(Fs, 1 / (2 * Math.PI * (1500 + 100e3 * Audio(K(1))) * 3.3e-9));
        _level = 0.6 * Level(K(2));
    }

    protected override double Circuit(double x)
    {
        // オペアンプは「入力の差を積分する」素子。帰還回路ごと解くので、利得を上げると帯域が狭まり、
        // 大きく振れるとスルーレートで三角波に近づく、という実物の振る舞いが両方出る
        double b = (-_yc * (_v - _m) + _g1 * _u1 + _g2 * _u2) / (_y + _g1 + _g2);
        double v = (_v + _w * (x - b)) / (1 + _w * _alpha);
        _v = Rail(_v + Math.Clamp(v - _v, -_max, _max));
        _m = _alpha * _v + b;
        _u1 = (_u1 + _a1 * _m) / (1 + _a1);
        _u2 = (_u2 + _a2 * _m) / (1 + _a2);
        return _tone.Lp(_clip.Solve(_v / 1000)) * _level;
    }
}

/// <summary>MT-2 系。歪みの前に 1kHz を大きく持ち上げ、後ろで 105Hz と 4.9kHz を持ち上げる。</summary>
public sealed class Metal() : DrivePedal("mt", "メタルディストーション", "BOSS MT-2 系", "#4A4D57",
    "強烈な歪みと、よく効く 3 バンド EQ。MID で「ドンシャリ」から抜ける音まで",
    new Knob("DIST", 0.5), new Knob("LOW", 0.5), new Knob("MID", 0.35), new Knob("MID FREQ", 0.4), new Knob("HIGH", 0.5), new Knob("LEVEL", 0.5))
{
    readonly Rc _h1 = new(), _h2 = new(), _lp = new(), _hG = new();
    readonly Biquad _pre = new(), _cut = new(), _hi = new(), _lo = new(), _low = new(), _mid = new(), _high = new();
    readonly DiodeNode _clip = new();
    double _gain, _level;

    protected override void Reset()
    {
        base.Reset();
        foreach (var f in (Rc[])[_h1, _h2, _lp, _hG]) f.Reset();
        foreach (var f in (Biquad[])[_pre, _cut, _hi, _lo, _low, _mid, _high]) f.Reset();
        _clip.Reset();
    }

    protected override void Update()
    {
        _h1.Set(Fs, 106);
        _h2.Set(Fs, 48);
        _lp.Set(Fs, 7200);
        _pre.Resonance(Fs, 960, 1.66, Db(36));
        _gain = 1 + 250 * Audio(K(0));
        _clip.Set(Fs, 2200, 2.2e-9);
        // 後段の固定 EQ。中心と Q は回路から、持ち上げ量は推定
        _cut.HighShelf((int)Fs, 2500, -10);
        _hi.Resonance(Fs, 4898, 2.2, Db(12));
        _lo.Resonance(Fs, 105, 3, Db(12));
        _low.Resonance(Fs, 105, 0.8, Db(Lerp(-20, 20, K(1))));
        _mid.Resonance(Fs, Exp(240, 4700, K(3)), 0.9, Db(Lerp(-15, 15, K(2))));
        _high.HighShelf((int)Fs, 3500, Lerp(-20, 20, K(4)));
        _level = 0.35 * Level(K(5));
    }

    protected override double Circuit(double x)
    {
        double v = Rail(_lp.Lp(_pre.Run(_h2.Hp(_h1.Hp(x)))));
        v = _clip.Solve(Rail(v * _gain) / 2200);
        v = _lo.Run(_hi.Run(_cut.Run(v)));
        return _high.Run(_mid.Run(_low.Run(v))) * _level;
    }
}

/// <summary>Big Muff 系。帰還にダイオードの入った増幅段を 2 つ重ね、最後に 1kHz のへこんだトーン。</summary>
public sealed class BigFuzz() : DrivePedal("muff", "サステインファズ", "Electro-Harmonix Big Muff 系", "#A8A49A",
    "壁のように厚く、長く伸びる。オルタナやサイケのソロに",
    new Knob("SUSTAIN", 0.6), new Knob("TONE", 0.5), new Knob("VOLUME", 0.45))
{
    const double Rf = 470e3;
    readonly Rc _h0 = new(), _l0 = new(), _h1 = new(), _h2 = new();
    readonly DiodeNode _c1 = new(), _c2 = new();
    readonly Biquad _tone = new();
    double _sustain, _level;
    static readonly double G0 = Db(16.7), I1 = Db(23.4) / Rf, I2 = Db(25.2) / Rf, G3 = Db(13);

    protected override void Reset()
    {
        base.Reset();
        foreach (var f in (Rc[])[_h0, _l0, _h1, _h2]) f.Reset();
        _c1.Reset(); _c2.Reset(); _tone.Reset();
    }

    protected override void Update()
    {
        _h0.Set(Fs, 3.8);
        _l0.Set(Fs, 1200);
        _h1.Set(Fs, 55);
        _h2.Set(Fs, 94);
        _c1.Set(Fs, Rf, 1 / (2 * Math.PI * Rf * 1780));
        _c2.Set(Fs, Rf, 1 / (2 * Math.PI * Rf * 1170));
        _sustain = (1e3 + 100e3 * K(0)) / 101e3;
        BlendTone(_tone, Fs, K(1), 39e3, 10e-9, 4e-9, 22e3, 100e3, 1e6);
        _level = Level(K(2));
    }

    protected override double Circuit(double x)
    {
        double v = Rail(G0 * _l0.Lp(_h0.Hp(x))) * _sustain;
        v = -_c1.Solve(I1 * _h1.Hp(v));
        v = -_c2.Solve(I2 * _h2.Hp(v));
        return G3 * _tone.Run(v) * _level * 0.5;
    }
}

/// <summary>
/// Fuzz Face 系。トランジスタ 2 個の飽和だけで歪む。強く弾くほど片側から潰れて矩形波に近づき、
/// 余韻ではブツブツと途切れていく。バイアスの動きを近似したモデル。
/// </summary>
public sealed class RoundFuzz() : DrivePedal("ff", "ビンテージファズ", "Arbiter Fuzz Face 系", "#C2473D",
    "60 年代のファズ。手元のボリュームを絞ると、鈴鳴りのクリーンに近づく",
    new Knob("FUZZ", 0.7), new Knob("VOLUME", 0.6))
{
    readonly Rc _in = new(), _mid = new(), _load = new(), _out = new(), _env = new();
    double _gain, _level;

    protected override void Reset()
    {
        base.Reset();
        foreach (var f in (Rc[])[_in, _mid, _load, _out, _env]) f.Reset();
    }

    protected override void Update()
    {
        _in.Set(Fs, 14);
        _mid.Set(Fs, 8);
        _load.Set(Fs, 5500);    // 入力インピーダンスが低く、ピックアップの高域が落ちる
        _out.Set(Fs, 31);
        _env.Set(Fs, 6);
        _gain = Exp(8.2, 280, K(0));
        _level = Level(K(1));
    }

    protected override double Circuit(double x)
    {
        double v = _load.Lp(_in.Hp(x)) * Db(18.6);
        v = v > 0 ? 0.65 * Math.Tanh(v / 0.65) : 3 * Math.Tanh(v / 3);        // Q1: 片側の余裕は 0.6V しかない
        double bias = 0.6 * _env.Lp(Math.Abs(v));                             // 大きな音の間だけ動作点がずれる
        v = -(_mid.Hp(v) * _gain * 0.25 + bias);
        v = v > 0 ? 4.2 * Math.Tanh(v / 4.2) : 3.2 * Math.Tanh(v / 3.2);      // Q2: 9V の上下で切れる
        return _out.Hp(v) * 0.07 * _level;
    }
}
