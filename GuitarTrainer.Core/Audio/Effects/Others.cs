namespace GuitarTrainer.Core.Audio.Effects;

// ---------------------------------------------------------------- ダイナミクス・フィルター

/// <summary>NS-2 系。判定は、エフェクターに入る前のギターの音で行う(歪みのノイズに惑わされない)。</summary>
public sealed class NoiseSuppressor() : Pedal("ns", "ノイズサプレッサー", "BOSS NS-2 系", "#D9D9DE",
    "弾いていない間の「ジー」を消す。ハイゲインの必需品。歪みの後ろに置く",
    new Knob("THRESH", 0.35), new Knob("DECAY", 0.3))
{
    double _env, _gain, _thr, _rel, _att, _fall;

    protected override void Reset() => (_env, _gain) = (0, 1);
    protected override void Update()
    {
        _thr = Db(Lerp(-75, -30, K(0)));
        _rel = Math.Exp(-1 / (0.02 * Sr));
        _att = 1 - Math.Exp(-1 / (0.0008 * Sr));
        _fall = Math.Exp(-1 / (Exp(0.02, 0.8, K(1)) * Sr));
    }
    protected override void Run(float[] l, float[] r, float[] key, int n)
    {
        for (int i = 0; i < n; i++)
        {
            _env = Math.Max(Math.Abs(key[i]), _env * _rel);
            // 開く閾値と閉じる閾値をずらし、境目でばたつかないようにする
            if (_env > _thr) _gain += (1 - _gain) * _att;
            else if (_env < _thr * 0.6) _gain *= _fall;
            l[i] *= (float)_gain;
            r[i] *= (float)_gain;
        }
    }
}

/// <summary>CS-3 系。強い音を抑え、弱い音を持ち上げて粒をそろえる。VCA の動作をまねたモデル。</summary>
public sealed class Compressor() : MonoPedal("cs", "コンプレッサー", "BOSS CS-3 系", "#3E7FC1",
    "音の粒をそろえて伸びを足す。カッティングやクリーンのアルペジオに",
    new Knob("LEVEL", 0.5), new Knob("TONE", 0.5), new Knob("ATTACK", 0.4), new Knob("SUSTAIN", 0.5))
{
    readonly Biquad _tone = new();
    double _env, _g, _thr, _make, _att, _rel;

    protected override void Reset() { _env = 0; _g = 0; _tone.Reset(); }
    protected override void Update()
    {
        double thrDb = Lerp(-14, -46, K(3));      // 左いっぱいではピークだけ抑えるリミッター
        _thr = thrDb;
        // 普通に弾いた強さ(ピーク -14dB)が、圧縮しても同じ大きさで出るように補正する
        _make = (-14 - thrDb) * (1 - 1 / 8.0) + Lerp(-20, 20, K(0));
        _att = 1 - Math.Exp(-1 / (Exp(0.0008, 0.05, K(2)) * Sr));
        _rel = 1 - Math.Exp(-1 / (0.15 * Sr));
        _tone.HighShelf(Sr, 2500, Lerp(-10, 10, K(1)));
    }
    protected override double Tick(double x)
    {
        _env = Math.Max(Math.Abs(x), _env * (1 - 1.0 / (0.03 * Sr)));
        double over = 20 * Math.Log10(_env + 1e-6) - _thr;
        double want = over > 0 ? -over * (1 - 1 / 8.0) : 0;     // 8:1
        _g += (want - _g) * (want < _g ? _att : _rel);
        return Math.Clamp(_tone.Run(x) * Db(Math.Min(_g + _make, 40)), -4.5, 4.5);   // 9V 電源の頭打ち
    }
}

/// <summary>Cry Baby 系ワウ。450Hz〜1.6kHz を動く鋭い山。足の代わりに、弾く強さや一定の周期でも動かせる。</summary>
public sealed class Wah() : MonoPedal("wah", "ワウ", "Dunlop Cry Baby 系", "#2B2D35",
    "「ワウワウ」と口を開け閉めする音。自動=弾く強さで開く / 周期=一定に揺れる / 固定=つまみの位置で止める",
    new Knob("動かし方", 0, "自動", "周期", "固定"), new Knob("ペダル", 0.4), new Knob("感度・速さ", 0.5))
{
    readonly TriangleLfo _lfo = new();
    double _env, _pos, _s1, _s2, _rel, _slew;
    protected override void Reset() { _env = _pos = _s1 = _s2 = 0; _lfo.Reset(); }
    protected override void Update()
    {
        _lfo.Set(Sr, Exp(0.4, 6, K(2)));
        _rel = Math.Exp(-1 / (0.12 * Sr));
        _slew = 1 - Math.Exp(-1 / (0.008 * Sr));
    }
    protected override double Tick(double x)
    {
        _env = Math.Max(Math.Abs(x), _env * _rel);
        double lfo = _lfo.Next();
        double want = Knobs[0].Index switch
        {
            0 => K(1) * 0.5 + Math.Tanh(_env * Exp(1, 20, K(2))),
            1 => 0.5 + 0.5 * lfo,
            _ => K(1),
        };
        _pos += (Math.Clamp(want, 0, 1) - _pos) * _slew;
        // かかとで鋭く、つま先で緩い(Q 8→2)。山の高さは最大 18dB
        double f = Exp(450, 1600, _pos), q = Exp(8, 2, _pos), g = Math.Tan(Math.PI * f / Sr), k = 1 / q;
        double hp = (x - (g + k) * _s1 - _s2) / (1 + g * (g + k)), bp = g * hp + _s1, lp = g * bp + _s2;
        (_s1, _s2) = (g * hp + bp, g * bp + lp);
        return bp * k * Db(18 - 4 * _pos);
    }
}

/// <summary>GE-7 系。100Hz〜3.2kHz は山、6.4kHz はそこから上全部。谷も山も ±15dB。</summary>
public sealed class GraphicEq() : MonoPedal("ge", "7 バンド EQ", "BOSS GE-7 系", "#D8D4C6",
    "音の高さごとに上げ下げ。歪みの後ろで音色作り、アンプの前で音量ブーストに。真ん中が 0",
    new Knob("100", 0.5), new Knob("200", 0.5), new Knob("400", 0.5), new Knob("800", 0.5),
    new Knob("1.6k", 0.5), new Knob("3.2k", 0.5), new Knob("6.4k", 0.5), new Knob("LEVEL", 0.5))
{
    readonly Biquad[] _b = [new(), new(), new(), new(), new(), new(), new()];
    double _level;
    protected override void Reset() { foreach (var b in _b) b.Reset(); }
    protected override void Update()
    {
        double max = Db(15);
        for (int i = 0; i < 6; i++)
        {
            double db = Lerp(-15, 15, K(i)), g = Db(Math.Abs(db));
            // 実機のジャイレーター(200Hz: 82k/330Ω/33n)から Q≈3.4。控えめに上げるほど裾が広がる
            double q = Math.Max(0.5, 3.4 * (g - 1) / (max - 1));
            _b[i].Resonance(Sr, 100 << i, q, Db(db));
        }
        _b[6].HighShelf(Sr, 5000, Lerp(-15, 15, K(6)));
        _level = Db(Lerp(-15, 15, K(7)));
    }
    protected override double Tick(double x)
    {
        foreach (var b in _b) x = b.Run(x);
        return x * _level;
    }
}

/// <summary>
/// OC-2 系。波の山ごとに切り替わるフリップフロップで、原音の上下を 1 周期おきに反転させて
/// 1 オクターブ下を、それをもう一度割って 2 オクターブ下を作る。単音専用なのも実機どおり。
/// </summary>
public sealed class Octave() : MonoPedal("oc", "オクターブ", "BOSS OC-2 系", "#8C6A4F",
    "1・2 オクターブ下の音を足す。単音で弾くこと(和音では音が暴れるのも実機どおり)",
    new Knob("OCT 2", 0.3), new Knob("OCT 1", 0.7), new Knob("DIRECT", 0.7))
{
    readonly Biquad _in1 = new(), _in2 = new(), _l1 = new(), _l1b = new(), _l2 = new(), _l2b = new();
    double _peak, _prev;
    bool _armed;
    int _count;
    protected override void Reset()
    {
        foreach (var f in (Biquad[])[_in1, _in2, _l1, _l1b, _l2, _l2b]) f.Reset();
        (_peak, _prev, _armed, _count) = (0, 0, false, 0);
    }
    protected override void Update()
    {
        _in1.Lowpass(Sr, 400); _in2.Lowpass(Sr, 700);
        _l1.Lowpass(Sr, 260); _l1b.Lowpass(Sr, 260);
        _l2.Lowpass(Sr, 130); _l2b.Lowpass(Sr, 130);
    }
    protected override double Tick(double x)
    {
        double y = _in2.Run(_in1.Run(x));
        _peak = Math.Max(Math.Abs(y), _peak * (1 - 1.0 / (0.05 * Sr)));
        // 谷を通ってから次の山の頂上に来たら 1 周期
        if (y < -0.3 * _peak) _armed = true;
        if (_armed && y < _prev && _prev > 0.5 * _peak && _peak > 1e-4) { _count = (_count + 1) & 3; _armed = false; }
        _prev = y;
        double o1 = _l1b.Run(_l1.Run((_count & 1) == 0 ? y : -y));
        double o2 = _l2b.Run(_l2.Run(_count < 2 ? o1 : -o1));
        return 2.2 * K(0) * o2 + 1.8 * K(1) * o1 + K(2) * x;
    }
}

// ---------------------------------------------------------------- 揺らし系

/// <summary>Phase 90 系。4 段のオールパスを原音に混ぜ、動く 2 つの谷を作る。</summary>
public sealed class Phaser() : MonoPedal("ph", "フェイザー", "MXR Phase 90 系", "#F08A24",
    "シュワシュワと回る音。つまみは速さだけ。タイプ「ブロック」は響きが強く、「スクリプト」は柔らかい",
    new Knob("SPEED", 0.3), new Knob("タイプ", 0, "ブロック", "スクリプト"))
{
    readonly Rc[] _a = [new(), new(), new(), new()];
    readonly TriangleLfo _lfo = new();
    double _fb;
    protected override void Reset() { foreach (var a in _a) a.Reset(); _fb = 0; _lfo.Reset(); }
    protected override void Update() => _lfo.Set(Sr, Exp(0.1, 8, K(0)));
    protected override double Tick(double x)
    {
        // 47nF と 22kΩ//JFET で 154Hz〜。JFET の曲がりで三角波が丸くなる
        double f = Exp(160, 1700, 0.5 + 0.5 * Math.Sin(Math.PI / 2 * _lfo.Next()));
        double y = x + (Knobs[1].Index == 0 ? 0.35 : 0) * _fb;
        foreach (var a in _a) { a.Set(Sr, f); y = a.Ap(y); }
        _fb = y;
        return 0.6 * (x + y);
    }
}

/// <summary>BBD 素子(バケツリレー)で遅らせた音の質感: 帯域制限と軽い飽和。</summary>
sealed class Bbd
{
    readonly DelayLine _d = new();
    readonly Biquad _pre = new(), _post = new();
    public void Prepare(int samples) => _d.Resize(samples);
    public void Set(int sr, double fc) { _pre.Lowpass(sr, Math.Min(fc, sr * 0.45)); _post.Lowpass(sr, Math.Min(fc, sr * 0.45)); }
    public void Reset() { _d.Clear(); _pre.Reset(); _post.Reset(); }
    public double Read(double samples) => _post.Run(_d.Read(samples));
    public void Write(double x)
    {
        double y = _pre.Run(x);
        _d.Write(1.5 * Math.Tanh(y / 1.5));
    }
}

/// <summary>CE-2 系。1024 段の BBD を三角波で揺らし、原音と 1:1 で混ぜる。</summary>
public sealed class Chorus() : MonoPedal("ce", "コーラス", "BOSS CE-2 系", "#5BB8D4",
    "2 本で弾いているような広がり。80 年代のクリーン、ジャズにも",
    new Knob("RATE", 0.35), new Knob("DEPTH", 0.5))
{
    readonly Bbd _b = new();
    readonly TriangleLfo _lfo = new();
    double _depth;
    protected override void Prepare() => _b.Prepare(Sr / 20);
    protected override void Reset() { _b.Reset(); _lfo.Reset(); }
    protected override void Update()
    {
        _b.Set(Sr, 6700);
        _lfo.Set(Sr, Exp(0.3, 3.5, K(0)));
        _depth = 0.0018 * K(1);
    }
    protected override double Tick(double x)
    {
        double y = _b.Read((0.0072 + _depth * _lfo.Next()) * Sr);
        _b.Write(x);
        return 0.7 * (x + y);
    }
}

/// <summary>BF-2 系。1〜13ms の短い遅れを動かし、出力を入力へ戻して鋭い櫛形にする。</summary>
public sealed class Flanger() : MonoPedal("bf", "フランジャー", "BOSS BF-2 系", "#7A63B8",
    "ジェット機のような「シュワー」。歪みと合わせると派手になる",
    new Knob("MANUAL", 0.5), new Knob("DEPTH", 0.7), new Knob("RATE", 0.35), new Knob("RES", 0.6))
{
    readonly Bbd _b = new();
    readonly TriangleLfo _lfo = new();
    protected override void Prepare() => _b.Prepare(Sr / 20);
    protected override void Reset() { _b.Reset(); _lfo.Reset(); }
    protected override void Update() { _b.Set(Sr, 10000); _lfo.Set(Sr, Exp(1 / 16.0, 8, K(2))); }
    protected override double Tick(double x)
    {
        double c = K(0), span = Math.Min(0.5, 0.5 * K(1));
        double ms = Exp(1, 13, Math.Clamp(c + span * _lfo.Next(), 0, 1));
        double y = _b.Read(ms * 0.001 * Sr);
        _b.Write(x + 0.88 * K(3) * y);
        return 0.65 * (x + y);
    }
}

/// <summary>TR-2 系。音量を周期的に上げ下げする。WAVE は三角波から矩形波へ。</summary>
public sealed class Tremolo() : MonoPedal("tr", "トレモロ", "BOSS TR-2 系", "#4C9A7D",
    "音量が揺れる。WAVE を右いっぱいにすると、断続する音になる",
    new Knob("RATE", 0.45), new Knob("WAVE", 0.2), new Knob("DEPTH", 0.7))
{
    readonly TriangleLfo _lfo = new();
    double _g;
    protected override void Reset() { _lfo.Reset(); _g = 1; }
    protected override void Update() => _lfo.Set(Sr, 1000 / Exp(900, 90, K(0)));
    protected override double Tick(double x)
    {
        double w = Math.Clamp(_lfo.Next() * Exp(1, 40, K(1)), -1, 1);
        _g += (1 - K(2) * (0.5 - 0.5 * w) - _g) * (1 - Math.Exp(-1 / (0.0015 * Sr)));
        return x * _g * 1.15;
    }
}

// ---------------------------------------------------------------- 空間系

/// <summary>DM-2 系。繰り返すたびに暗く、丸くなる。INTENSITY を上げ切ると発振するのも実機どおり。</summary>
public sealed class AnalogDelay() : MonoPedal("dm", "アナログディレイ", "BOSS DM-2 系", "#B5486A",
    "暗く温かいこだま。原音の後ろに溶け込む。INTENSITY 最大付近は発振するので音量注意",
    new Knob("REPEAT", 0.7), new Knob("ECHO", 0.5), new Knob("INTENS", 0.4))
{
    readonly Bbd _b = new();
    double _time, _want;
    protected override void Prepare() => _b.Prepare((int)(0.4 * Sr));
    protected override void Reset() { _b.Reset(); _time = 0; }
    protected override void Update()
    {
        double sec = Exp(0.02, 0.3, K(0));
        _want = sec * Sr;
        if (_time == 0) _time = _want;
        _b.Set(Sr, Exp(5000, 2200, K(0)));     // 長くするほどクロックが下がり、帯域が狭くなる
    }
    protected override double Tick(double x)
    {
        _time += (_want - _time) * (8.0 / Sr);  // 回すと音程がうねる
        double y = _b.Read(_time);
        _b.Write(x + 1.05 * K(2) * y);
        return x + 1.1 * K(1) * y;
    }
}

/// <summary>DD-3 系。劣化の少ない、はっきりしたこだま。40Hz〜7kHz、最大 800ms。</summary>
public sealed class DigitalDelay() : MonoPedal("dd", "デジタルディレイ", "BOSS DD-3 系", "#E6E3DA",
    "くっきり返るこだま。S=〜50ms / M=〜200ms / L=〜800ms",
    new Knob("LEVEL", 0.4), new Knob("F.BACK", 0.35), new Knob("TIME", 0.5), new Knob("MODE", 2, "S", "M", "L"))
{
    readonly DelayLine _d = new();
    readonly Rc _hp = new();
    readonly Biquad _lp = new();
    double _time, _want;
    protected override void Prepare() => _d.Resize((int)(0.85 * Sr));
    protected override void Reset() { _d.Clear(); _hp.Reset(); _lp.Reset(); _time = 0; }
    protected override void Update()
    {
        double max = Knobs[3].Index switch { 0 => 50, 1 => 200, _ => 800 };
        _want = Lerp(max / 4, max, K(2)) * 0.001 * Sr;
        if (_time == 0) _time = _want;
        _hp.Set(Sr, 40);
        _lp.Lowpass(Sr, 7000);
    }
    /// <summary>今のつまみでの遅れ(ミリ秒)。</summary>
    public double TimeMs => _want * 1000 / Sr;
    protected override double Tick(double x)
    {
        _time += (_want - _time) * (12.0 / Sr);
        double y = _d.Read(_time);
        _d.Write(_lp.Run(_hp.Hp(x + 0.97 * K(1) * y)));
        return x + K(0) * y;
    }
}

/// <summary>リバーブ(RV 系の代表的な 3 タイプ)。8 本の遅延線を混ぜ合わせる残響。ステレオ。</summary>
public sealed class Reverb() : Pedal("rv", "リバーブ", "BOSS RV 系", "#6C7FA8",
    "部屋の響き。スプリング=アンプ内蔵風 / プレート=明るく密 / ホール=広い会場",
    new Knob("LEVEL", 0.35), new Knob("TONE", 0.5), new Knob("TIME", 0.4), new Knob("MODE", 0, "スプリング", "プレート", "ホール"))
{
    static readonly double[] Ms = [29.7, 37.1, 41.1, 43.7, 53.3, 59.9, 67.1, 73.7];
    static readonly double[] Size = [0.75, 0.6, 1.25];
    readonly DelayLine[] _d = [.. Enumerable.Range(0, 8).Select(_ => new DelayLine())];
    readonly Rc[] _damp = [.. Enumerable.Range(0, 8).Select(_ => new Rc())];
    readonly DelayLine _preDelay = new();
    readonly DelayLine[] _diff = [new(), new(), new(), new()];
    readonly Rc[] _disp = [.. Enumerable.Range(0, 24).Select(_ => new Rc())];
    readonly Rc _hp = new();
    readonly Biquad _band = new();
    readonly double[] _g = new double[8], _len = new double[8], _y = new double[8];
    double _pre;

    protected override void Prepare()
    {
        foreach (var d in _d) d.Resize((int)(0.1 * Sr));
        foreach (var d in _diff) d.Resize((int)(0.02 * Sr));
        _preDelay.Resize((int)(0.05 * Sr));
    }
    protected override void Reset()
    {
        foreach (var d in _d.Concat(_diff).Append(_preDelay)) d.Clear();
        foreach (var f in _damp.Concat(_disp).Append(_hp)) f.Reset();
        _band.Reset();
    }
    protected override void Update()
    {
        int mode = Knobs[3].Index;
        double rt = Exp(0.4, mode == 2 ? 8 : 4, K(2)), fc = Exp(1800, 12000, K(1)) * (mode == 0 ? 0.6 : 1);
        for (int i = 0; i < 8; i++)
        {
            _len[i] = Ms[i] * 0.001 * Size[mode] * Sr;
            _g[i] = Math.Pow(10, -3 * _len[i] / Sr / rt);
            _damp[i].Set(Sr, fc);
        }
        _pre = (mode == 2 ? 0.025 : mode == 1 ? 0.003 : 0.012) * Sr;
        _hp.Set(Sr, mode == 0 ? 160 : 90);
        _band.Lowpass(Sr, mode == 0 ? 4500 : 11000);
        foreach (var f in _disp) f.Set(Sr, 1200);
    }
    static readonly double[] DiffMs = [4.77, 3.59, 12.73, 9.31];
    protected override void Run(float[] l, float[] r, float[] key, int n)
    {
        double wet = 0.9 * K(0);
        bool spring = Knobs[3].Index == 0;
        for (int i = 0; i < n; i++)
        {
            double x = _preDelay.Read(_pre);
            _preDelay.Write(_band.Run(_hp.Hp(0.5 * (l[i] + r[i]))));
            // 金属のばねは高い音ほど遅れて伝わる(「ピチャン」の正体)
            if (spring) foreach (var f in _disp) x = f.Ap(x);
            for (int k = 0; k < 4; k++)
            {
                double d = _diff[k].Read(DiffMs[k] * 0.001 * Sr), v = x - 0.6 * d;
                _diff[k].Write(v);
                x = d + 0.6 * v;
            }
            double sum = 0;
            for (int k = 0; k < 8; k++) sum += _y[k] = _g[k] * _damp[k].Lp(_d[k].Read(_len[k]));
            for (int k = 0; k < 8; k++) _d[k].Write(x * 0.35 + _y[k] - sum / 4);
            l[i] += (float)(wet * (_y[0] - _y[2] + _y[4] - _y[6]));
            r[i] += (float)(wet * (_y[1] - _y[3] + _y[5] - _y[7]));
        }
    }
}
