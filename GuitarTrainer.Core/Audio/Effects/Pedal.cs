namespace GuitarTrainer.Core.Audio.Effects;

/// <summary>つまみ 1 つ。実機と同じく目盛りだけを持つ(0〜1)。Choices があれば切り替えスイッチ。</summary>
public sealed class Knob(string name, double initial, params string[] choices)
{
    readonly double _initial = initial;
    double _value = initial;
    public string Name => name;
    public double Default => _initial;
    public string[] Choices => choices;
    public bool IsSwitch => choices.Length > 0;

    /// <summary>つまみ=0〜1、スイッチ=選択肢の番号。</summary>
    public double Value
    {
        get => _value;
        set
        {
            if (double.IsFinite(value)) _value = IsSwitch ? Math.Clamp(Math.Round(value), 0, choices.Length - 1) : Math.Clamp(value, 0, 1);
        }
    }
    public int Index => (int)Value;

    /// <summary>音に効いている値。急に回しても「ジリッ」と鳴らないよう少しずつ追いつく。</summary>
    internal double Live = initial;
    internal bool Follow()
    {
        double d = _value - Live;
        if (d == 0) return false;
        Live = IsSwitch || Math.Abs(d) < 0.002 ? _value : Live + d * 0.35;
        return true;
    }
    internal void Snap() => Live = _value;
}

/// <summary>
/// エフェクター 1 台。信号の 1.0 を 1V とみなし、回路の電圧をそのまま計算する。
/// Model は手本にした実機。名前は説明のためで、各メーカーの製品ではない。
/// </summary>
public abstract class Pedal(string id, string name, string model, string color, string desc, params Knob[] knobs)
{
    public string Id => id;
    public string Name => name;
    public string Model => model;
    public string Color => color;
    public string Desc => desc;
    public Knob[] Knobs => knobs;
    public virtual bool On { get; set; }

    protected int Sr = 48000;
    double _mix;
    bool _cold = true;
    float[] _dryL = [], _dryR = [];

    protected double K(int i) => knobs[i].Live;
    /// <summary>回路定数をつまみから計算し直す。</summary>
    protected virtual void Update() { }
    /// <summary>残っている音・フィルターの状態を消す。</summary>
    protected virtual void Reset() { }
    protected virtual void Prepare() { }
    protected abstract void Run(float[] l, float[] r, float[] key, int n);

    public void Configure(int sampleRate)
    {
        Sr = sampleRate;
        foreach (var k in knobs) k.Snap();
        Prepare();
        Reset();
        Update();
        _cold = true;
        _mix = 0;
    }

    /// <param name="key">エフェクターを通る前のギターの音(ノイズゲートが音の有無を見るのに使う)。</param>
    public void Process(float[] l, float[] r, float[] key, int n)
    {
        bool on = On;
        if (!on && _mix <= 0) { _cold = true; return; }
        if (_cold)
        {
            // 踏んだ瞬間に、前に踏んだときの残響が鳴り出さないように
            foreach (var k in knobs) k.Snap();
            Reset();
            Update();
            _cold = false;
        }
        bool changed = false;
        foreach (var k in knobs) changed |= k.Follow();
        if (changed) Update();

        bool fading = on ? _mix < 1 : true;
        if (fading)
        {
            if (_dryL.Length < n) (_dryL, _dryR) = (new float[n], new float[n]);
            Array.Copy(l, _dryL, n);
            Array.Copy(r, _dryR, n);
        }
        Run(l, r, key, n);
        if (fading)
        {
            double step = (on ? 1 : -1) / (0.008 * Sr);   // 8ms で切り替え
            for (int i = 0; i < n; i++)
            {
                _mix = Math.Clamp(_mix + step, 0, 1);
                l[i] = (float)(_dryL[i] + _mix * (l[i] - _dryL[i]));
                r[i] = (float)(_dryR[i] + _mix * (r[i] - _dryR[i]));
            }
        }
    }

    /// <summary>音量つまみの効き。真ん中で約 -9dB。</summary>
    protected static double Level(double k) => Math.Pow(k, 1.5);
    /// <summary>A カーブ(対数)のポット。真ん中で全体の 10%。</summary>
    protected static double Audio(double k) => (Math.Pow(81, k) - 1) / 80;
    protected static double Db(double db) => Math.Pow(10, db / 20);
    protected static double Lerp(double a, double b, double k) => a + (b - a) * k;
    protected static double Exp(double a, double b, double k) => a * Math.Pow(b / a, k);
}

/// <summary>モノラルのエフェクター。ステレオの後ろに置かれたら左右を混ぜてから通す。</summary>
public abstract class MonoPedal(string id, string name, string model, string color, string desc, params Knob[] knobs)
    : Pedal(id, name, model, color, desc, knobs)
{
    protected abstract double Tick(double x);
    protected override void Run(float[] l, float[] r, float[] key, int n)
    {
        for (int i = 0; i < n; i++) l[i] = r[i] = (float)Tick(0.5 * (l[i] + r[i]));
    }
}
