namespace GuitarTrainer.Core.Audio.Effects;

/// <summary>ボードの状態(設定ファイルに保存する形)。</summary>
public sealed class BoardState
{
    public List<string> Order { get; set; } = [];
    public List<string> On { get; set; } = [];
    public Dictionary<string, double[]> Knobs { get; set; } = [];
    /// <summary>入力の増幅(dB)。インターフェースのつまみで足りないときの補正。</summary>
    public double InputDb { get; set; }
}

public sealed record BoardPreset(string Id, string Name, string Desc, AmpPreset Amp, (string Pedal, double[] Knobs)[] Pedals);

/// <summary>アンプもボードの 1 台として並べる。歪みはアンプの前、残響は後ろ、が基本。</summary>
public sealed class AmpPedal() : MonoPedal("amp", "アンプ", "キャビネット込み", "#6B4A2F",
    "画面上の「アンプ」で種類を選ぶ。歪みペダルはアンプ=クリーンと組み合わせるのが基本")
{
    public AmpSim Sim { get; } = new();
    public override bool On { get => Sim.Preset != AmpPreset.Off; set { } }
    protected override void Prepare() => Sim.Configure(Sr);
    protected override double Tick(double x) => x;
    protected override void Run(float[] l, float[] r, float[] key, int n)
    {
        for (int i = 0; i < n; i++) l[i] = 0.5f * (l[i] + r[i]);
        Sim.Process(l, n);
        Array.Copy(l, r, n);
    }
}

/// <summary>
/// エフェクターボード。並び順にエフェクターを通す。つまみと並びは UI スレッドから変え、
/// 音は入力(または出力)スレッドで作る。並びは配列の差し替えで渡すのでロックは要らない。
/// </summary>
public sealed class PedalBoard
{
    public AmpPedal Amp { get; } = new();
    /// <summary>既定の並び: 音の強弱を見るもの → 歪み → 音色 → 揺れ → アンプ → 空間。</summary>
    public Pedal[] All { get; }
    volatile Pedal[] _chain;
    float[] _key = [];
    double _in = 1;

    public PedalBoard()
    {
        All =
        [
            new Wah(), new Compressor(), new Octave(), new RoundFuzz(), new Overdrive(false), new Overdrive(true),
            new Distortion(), new Rat(), new BigFuzz(), new Metal(), new NoiseSuppressor(), new GraphicEq(),
            new Phaser(), new Flanger(), new Chorus(), new Tremolo(), Amp, new AnalogDelay(), new DigitalDelay(), new Reverb(),
        ];
        _chain = [.. All];
    }

    public IReadOnlyList<Pedal> Chain => _chain;
    public double InputDb { get; private set; }
    public bool AnyPedalOn => All.Any(p => p != Amp && p.On);
    /// <summary>直近のブロックの出力ピーク(メーター用)。</summary>
    public float OutPeak { get; private set; }

    public Pedal Find(string id) => All.First(p => p.Id == id);

    public void SetInput(double db)
    {
        InputDb = double.IsFinite(db) ? Math.Clamp(db, -12, 24) : 0;
        _in = Math.Pow(10, InputDb / 20);
    }

    public void Configure(int sampleRate) { foreach (var p in All) p.Configure(sampleRate); }

    /// <summary>1 つ前(-1)/後ろ(+1)へ動かす。</summary>
    public void Move(Pedal p, int dir)
    {
        var c = (Pedal[])_chain.Clone();
        int i = Array.IndexOf(c, p), j = i + dir;
        if (i < 0 || j < 0 || j >= c.Length) return;
        (c[i], c[j]) = (c[j], c[i]);
        _chain = c;
    }

    /// <summary>l にギターの音(モノラル)を入れて呼ぶ。l, r に加工後のステレオが入る。</summary>
    public void Process(float[] l, float[] r, int n)
    {
        if (_key.Length < n) _key = new float[n];
        for (int i = 0; i < n; i++) l[i] = r[i] = _key[i] = (float)(l[i] * _in);
        foreach (var p in _chain) p.Process(l, r, _key, n);
        float peak = 0;
        for (int i = 0; i < n; i++)
        {
            l[i] = Limit(l[i]);
            r[i] = Limit(r[i]);
            peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
        }
        OutPeak = peak;
    }

    /// <summary>0.8 までは素通し、そこから 1.0 へ丸める。発振などで耳やスピーカーを痛めないための最後の砦。</summary>
    static float Limit(float x)
    {
        if (!float.IsFinite(x)) return 0;
        float a = Math.Abs(x);
        return a <= 0.8f ? x : MathF.Sign(x) * (0.8f + 0.2f * MathF.Tanh((a - 0.8f) / 0.2f));
    }

    public BoardState Capture() => new()
    {
        Order = [.. _chain.Select(p => p.Id)],
        On = [.. All.Where(p => p != Amp && p.On).Select(p => p.Id)],
        Knobs = All.Where(p => p.Knobs.Length > 0).ToDictionary(p => p.Id, p => p.Knobs.Select(k => Math.Round(k.Value, 3)).ToArray()),
        InputDb = InputDb,
    };

    /// <summary>保存した状態に戻す。手で書き換えられたファイルや、機種の増減があっても壊れない。</summary>
    public void Apply(BoardState s)
    {
        (s.Order, s.On, s.Knobs) = (s.Order ?? [], s.On ?? [], s.Knobs ?? []);
        foreach (var p in All)
        {
            p.On = s.On.Contains(p.Id);
            if (s.Knobs.TryGetValue(p.Id, out var v) && v?.Length == p.Knobs.Length)
                for (int i = 0; i < v.Length; i++) p.Knobs[i].Value = v[i];
        }
        var known = s.Order.Distinct().Select(id => All.FirstOrDefault(p => p.Id == id)).OfType<Pedal>().ToList();
        // 保存後に増えた機種は、既定の並びで隣にいる機種の後ろへ入れる
        for (int i = 0; i < All.Length; i++)
            if (!known.Contains(All[i])) known.Insert(i == 0 ? 0 : known.IndexOf(All[i - 1]) + 1, All[i]);
        _chain = [.. known];
        SetInput(s.InputDb);
    }

    public void Apply(BoardPreset preset)
    {
        foreach (var p in All)
        {
            p.On = false;
            foreach (var k in p.Knobs) k.Value = k.Default;
        }
        foreach (var (id, knobs) in preset.Pedals)
        {
            var p = Find(id);
            for (int i = 0; i < knobs.Length; i++) p.Knobs[i].Value = knobs[i];
            p.On = true;
        }
        _chain = [.. All];
        Amp.Sim.Preset = preset.Amp;
    }

    public static readonly BoardPreset[] Presets =
    [
        new("clean", "きれいなクリーン", "コンプ+薄いコーラス+リバーブ。アルペジオに", AmpPreset.Clean,
            [("cs", [0.5, 0.55, 0.4, 0.4]), ("ce", [0.25, 0.4]), ("rv", [0.3, 0.6, 0.4, 1])]),
        new("funk", "ファンク・カッティング", "コンプで粒をそろえ、弾く強さでワウが開く", AmpPreset.Clean,
            [("cs", [0.5, 0.65, 0.3, 0.6]), ("wah", [0, 0.3, 0.5]), ("rv", [0.15, 0.5, 0.2, 1])]),
        new("jazz", "ジャズ", "高音を抑えた丸い音に、部屋の響きを少し", AmpPreset.Clean,
            [("ge", [0.55, 0.55, 0.55, 0.5, 0.4, 0.25, 0.15, 0.72]), ("rv", [0.22, 0.3, 0.35, 1])]),
        new("blues", "ブルース", "軽いオーバードライブ。強く弾いたときだけ歪む", AmpPreset.Clean,
            [("sd", [0.3, 0.5, 0.8]), ("rv", [0.3, 0.45, 0.35, 0])]),
        new("rock", "クラシックロック", "軽く歪んだアンプを、オーバードライブで押す", AmpPreset.Crunch,
            [("ts", [0.35, 0.55, 0.65]), ("rv", [0.18, 0.5, 0.3, 1])]),
        new("hard", "ハードロック", "ザクザクした硬い歪み。パワーコードとミュートに", AmpPreset.Clean,
            [("ds", [0.65, 0.45, 0.85]), ("ns", [0.35, 0.3]), ("rv", [0.12, 0.5, 0.25, 1])]),
        new("metal", "メタル", "真ん中を削った深い歪み。ノイズサプレッサーで止まる", AmpPreset.Clean,
            [("mt", [0.55, 0.6, 0.25, 0.35, 0.55, 0.55]), ("ns", [0.45, 0.15])]),
        new("lead", "リードソロ", "伸びる歪みに、こだまを添える", AmpPreset.Clean,
            [("rat", [0.65, 0.35, 0.5]), ("ns", [0.3, 0.5]), ("dd", [0.35, 0.35, 0.5, 2]), ("rv", [0.2, 0.5, 0.4, 2])]),
        new("grunge", "グランジ", "分厚いファズの壁", AmpPreset.Clean,
            [("muff", [0.7, 0.45, 0.5]), ("ns", [0.35, 0.4])]),
        new("psyche", "サイケデリック", "60 年代のファズに、回るフェイザーと暗いこだま", AmpPreset.Clean,
            [("ff", [0.7, 0.65]), ("ph", [0.3, 0]), ("dm", [0.75, 0.45, 0.4])]),
        new("surf", "サーフ・60s", "揺れるトレモロと、ばねの響き", AmpPreset.Clean,
            [("tr", [0.5, 0.15, 0.6]), ("rv", [0.5, 0.6, 0.45, 0])]),
        new("eighties", "80 年代", "コーラスと、くっきりしたディレイ", AmpPreset.Clean,
            [("cs", [0.5, 0.6, 0.4, 0.5]), ("ce", [0.4, 0.65]), ("dd", [0.35, 0.3, 0.4, 2]), ("rv", [0.25, 0.6, 0.45, 1])]),
    ];
}
