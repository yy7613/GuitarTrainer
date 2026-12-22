using System.Diagnostics;
using System.Numerics;
using GuitarTrainer.Core.Audio;
using GuitarTrainer.Core.Audio.Effects;

/// <summary>
/// エフェクターの自己検証。期待値は、手本にした回路の定数から実装とは別に計算した値か、
/// 公開されている仕様の値。合成信号を実際に通して測る。
/// </summary>
static class SelfTestPedals
{
    static Action<bool, string, string> _check = null!;
    static void Check(bool ok, string name, string detail = "") => _check(ok, name, detail);
    const int Sr = 48000;

    public static readonly (string Name, Action Test)[] Parts =
        [("drives", Drives), ("modulation", Modulation), ("dynamics", Dynamics), ("space", Space), ("board", Board)];

    public static void Run(Action<bool, string, string> check, string? part)
    {
        _check = check;
        foreach (var (name, test) in Parts)
            if (part == null || part == name) test();
    }

    // ---------------------------------------------------------------- 測定

    static float[] Through(Pedal p, float[] x, int sr = Sr, float[]? right = null)
    {
        p.On = true;
        p.Configure(sr);
        var l = (float[])x.Clone();
        var r = right ?? new float[x.Length];
        Array.Copy(x, r, x.Length);
        for (int i = 0; i < x.Length; i += 480)
        {
            int n = Math.Min(480, x.Length - i);
            float[] bl = l[i..(i + n)], br = r[i..(i + n)], key = x[i..(i + n)];
            p.Process(bl, br, key, n);
            bl.CopyTo(l, i);
            br.CopyTo(r, i);
        }
        return l;
    }

    static float[] Sine(double hz, double amp, double sec = 1)
    {
        var y = new float[(int)(sec * Sr)];
        for (int i = 0; i < y.Length; i++) y[i] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / Sr));
        return y;
    }

    /// <summary>後半だけを使い、指定した周波数の振幅を測る(窓つき 1 点 DFT)。</summary>
    static double AmpAt(float[] y, double hz, int from = -1, int n = 0)
    {
        if (from < 0) (from, n) = (y.Length / 2, y.Length / 2);
        Complex s = 0;
        double w = 0;
        for (int i = 0; i < n; i++)
        {
            double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
            s += win * y[from + i] * Complex.FromPolarCoordinates(1, -2 * Math.PI * hz * i / Sr);
            w += win;
        }
        return 2 * s.Magnitude / w;
    }

    static double Db(double a) => 20 * Math.Log10(Math.Max(a, 1e-12));
    static double Rms(float[] y, int from = 0, int to = -1)
    {
        double s = 0;
        if (to < 0) to = y.Length;
        for (int i = from; i < to; i++) s += (double)y[i] * y[i];
        return Math.Sqrt(s / Math.Max(1, to - from));
    }
    /// <summary>歪まないほど小さい信号での利得(dB)。</summary>
    static double Gain(Pedal p, double hz, double amp = 2e-5) => Db(AmpAt(Through(p, Sine(hz, amp)), hz) / amp);
    static T With<T>(T p, params double[] knobs) where T : Pedal
    {
        for (int i = 0; i < knobs.Length; i++) p.Knobs[i].Value = knobs[i];
        return p;
    }

    // ---------------------------------------------------------------- 歪み

    static void Drives()
    {
        Console.WriteLine("歪み系: 回路の計算値との比較");

        // TS: 増幅段 |1+Zf/(R4+1/sC3)| とトーン回路を、複素インピーダンスから直接計算する
        const double leak = 2 * 2.52e-9 / (1.752 * 0.02585);   // 逆並列ダイオードの、ごく小さい信号での漏れ
        double worst = 0;
        foreach (double drive in new[] { 0.0, 1.0 })
            foreach (double tone in new[] { 0.2, 0.5, 0.9 })
                foreach (double hz in new[] { 100.0, 300, 720, 1500, 4000 })
                {
                    Complex s = new(0, 2 * Math.PI * hz);
                    double rf = drive == 0 ? 51e3 : 551e3;
                    Complex zf = 1 / (1 / new Complex(rf, 0) + leak + s * 51e-12), clip = 1 + zf / (4700 + 1 / (s * 0.047e-6));
                    double ra = 20e3 * (1 - tone), rb = 20e3 * tone;     // 帰還側 / 入力側
                    // 節点: 入力側 V、ワイパー W。出力 = V + 1k·(V-W)/ra
                    Complex zg = 220 + 1 / (s * 0.22e-6), w = (1 / ra + 1 / rb) / (1 / ra + 1 / rb + 1 / zg);
                    Complex v = 1 / (1 + 1000 * s * 0.22e-6 + 1000 * (1 - w) / rb), h = clip * v * (1 + 1000 * (1 - w) / ra);
                    worst = Math.Max(worst, Math.Abs(Gain(With(new Overdrive(false), drive, tone, 1), hz) - Db(0.8 * h.Magnitude)));
                }
        Check(worst < 0.5, "TS 系: 周波数特性(DRIVE×TONE×5 点)が回路計算と一致", $"最大差 {worst:F2} dB");

        // 倍音: 対称クリップは奇数倍音だけ、非対称は偶数倍音も出る
        double Even(Pedal p) { var y = Through(p, Sine(440, 0.2)); return Db(AmpAt(y, 880) / AmpAt(y, 440)); }
        double ts = Even(new Overdrive(false)), sd = Even(new Overdrive(true));
        Check(ts < -60 && sd > -35, "TS 系は対称、SD 系は非対称に歪む(2 次倍音)", $"TS {ts:F0} dB / SD {sd:F0} dB");

        // トーン回路の谷(前後の段の影響を除くため、回路だけを取り出して測る)
        (double Hz, double Depth) Notch(double rLp, double cLp, double cHp, double rHp, double pot)
        {
            var hz = Enumerable.Range(0, 60).Select(i => 150 * Math.Pow(30, i / 59.0)).ToArray();
            var g = hz.Select(f =>
            {
                var q = new Biquad();
                DrivePedal.BlendTone(q, Sr * 4, 0.5, rLp, cLp, cHp, rHp, pot, 1e6);
                double re = 0, im = 0;
                int n = (int)(40 * Sr * 4 / f);
                for (int i = 0; i < 2 * n; i++)
                {
                    double w = 2 * Math.PI * f * i / (Sr * 4), y = q.Run(Math.Sin(w));
                    if (i >= n) { re += y * Math.Sin(w); im += y * Math.Cos(w); }
                }
                return Db(2 * Math.Sqrt(re * re + im * im) / n);
            }).ToArray();
            int k = Array.IndexOf(g, g.Min());
            return (hz[k], g[k]);
        }
        var nd = Notch(6800, 0.1e-6, 0.022e-6, 6800, 20e3);
        var nm = Notch(39e3, 10e-9, 4e-9, 22e3, 100e3);
        // 節点方程式を別に解いた値: 646Hz / -14.9dB(つまみ中央。解析記事の「約 500Hz」は概算)
        Check(Math.Abs(nd.Hz / 646 - 1) < 0.05 && Math.Abs(nd.Depth + 14.9) < 0.5, "DS 系: トーンの谷が回路計算と一致", $"{nd.Hz:F0} Hz / {nd.Depth:F0} dB");
        Check(nm.Hz is > 800 and < 1250 && Math.Abs(nm.Depth + 13.5) < 2.5, "Big Muff 系: トーンの谷が約 1kHz・-13.5dB", $"{nm.Hz:F0} Hz / {nm.Depth:F1} dB");

        // RAT: FILTER の遮断周波数(1.5k+100k と 3.3nF で 475Hz)。全開(32kHz)との差で測る
        double dark = Gain(With(new Rat(), 0, 1, 1), 475) - Gain(With(new Rat(), 0, 0, 1), 475);
        Check(Math.Abs(dark + 3) < 0.7, "RAT 系: FILTER 最大の遮断が 475Hz", $"475Hz で {dark:F1} dB");
        // 最大利得: 開ループ利得 GBW/jf の有限さを入れた 1/(β + jf/GBW)
        double worstRat = 0;
        foreach (double f in new[] { 100.0, 300, 1000, 3000 })
        {
            Complex s = new(0, 2 * Math.PI * f), yg = 1 / (47 + 1 / (s * 2.2e-6)) + 1 / (560 + 1 / (s * 4.7e-6)), zf = 1 / (1 / 150100.0 + s * 100e-12);
            double want = Db(0.6 / (1 / (1 + zf * yg) + new Complex(0, f / 1e6)).Magnitude);
            worstRat = Math.Max(worstRat, Math.Abs(Gain(With(new Rat(), 1, 0, 1), f, 1e-6) - want));
        }
        Check(worstRat < 0.7, "RAT 系: 最大利得が LM308 の帯域で頭打ちになる曲線と一致", $"最大差 {worstRat:F2} dB");

        // MT-2: MID の効き
        double mid = Gain(With(new Metal(), 0, 0.5, 1, 0.5, 0.5, 1), 1062) - Gain(With(new Metal(), 0, 0.5, 0, 0.5, 0.5, 1), 1062);
        Check(Math.Abs(mid - 30) < 1.5, "MT 系: MID の可変幅が ±15dB", $"{mid:F1} dB");

        Console.WriteLine("歪み系: 音として成り立つか");
        foreach (var make in new Func<Pedal>[] { () => new Overdrive(false), () => new Overdrive(true), () => new Distortion(), () => new Rat(), () => new BigFuzz(), () => new Metal(), () => new RoundFuzz() })
        {
            // 折り返し: 4.1kHz を最大の歪みで通し、倍音ではない場所に出る成分を見る
            var p = make();
            p.Knobs[0].Value = 1;
            var y = Through(p, Sine(4100, 0.3));
            double alias = Enumerable.Range(3, 26).Select(k => 4100.0 * k).Where(f => f > Sr / 2)
                .Select(f => { double m = f % Sr; return m > Sr / 2 ? Sr - m : m; }).Where(f => f > 60 && f < 20000 && Math.Abs(f - 4100 * Math.Round(f / 4100)) > 60)
                .Max(f => AmpAt(y, f)) / AmpAt(y, 4100);
            // 音量: 既定のつまみで、原音と比べて極端に大きくも小さくもならない
            var dry = DemoPhrase.Render();
            double loud = Db(Rms(Through(make(), dry, DemoPhrase.SampleRate)) / Rms(dry));
            // 強く弾いても 6dB も増えない = 歪んで潰れている
            double comp = Db(Rms(Through(make(), Sine(220, 0.4))) / Rms(Through(make(), Sine(220, 0.1))));
            Check(Db(alias) < -45 && Math.Abs(loud) < 9 && comp < 7, p.Model, $"折り返し {Db(alias):F0} dB / 音量差 {loud:+0;-0} dB / 入力 +12dB → 出力 +{comp:F1} dB");
        }
    }

    // ---------------------------------------------------------------- 揺らし

    static float[] Noise(double sec, double amp, int seed = 1)
    {
        var rng = new Random(seed);
        var y = new float[(int)(sec * Sr)];
        for (int i = 0; i < y.Length; i++) y[i] = (float)(amp * (rng.NextDouble() * 2 - 1));
        return y;
    }

    static void Modulation()
    {
        Console.WriteLine("揺らし系:");
        // フェイザー: 谷が 2 つ。オールパス 4 段なので、間隔は (tan67.5°/tan22.5°)=5.83 倍
        var ph = With(new Phaser(), 0, 1);
        var h = Impulse(ph, 0.05);
        var hz = Enumerable.Range(0, 400).Select(i => 50 * Math.Pow(200, i / 399.0)).ToArray();
        var mag = hz.Select(f => Spec(h, f)).ToArray();
        var dips = Enumerable.Range(2, 396).Where(i => mag[i] < mag[i - 1] && mag[i] < mag[i + 1] && mag[i] < 0.12).Select(i => hz[i]).ToArray();
        Check(dips.Length == 2 && Math.Abs(dips[1] / dips[0] - 5.83) < 0.4, "Phase 90 系: 谷が 2 つで間隔 5.83 倍", string.Join(" / ", dips.Select(f => $"{f:F0}Hz")));

        // コーラス: 遅れて届く音が 5.12ms(MN3007 の最短)以上にある
        var ce = Impulse(With(new Chorus(), 0.3, 1), 0.05);
        int at = 100 + Enumerable.Range(100, 1500).Select(i => Math.Abs(ce[i])).ToList().IndexOf(Enumerable.Range(100, 1500).Max(i => Math.Abs(ce[i])));
        Check(at / 48.0 is > 5.1 and < 10, "CE 系: 遅れが MN3007 の範囲", $"{at / 48.0:F1} ms");
        // 音程の揺れ幅: 遅れの変化率ぶんだけ、原音の隣に成分が広がる
        var y = Through(With(new Chorus(), 0.6, 1), Sine(2000, 0.2, 3));
        double side = Enumerable.Range(4, 40).Max(k => AmpAt(y, 2000 + k, Sr, 2 * Sr));
        Check(Db(side / 0.2) > -30, "CE 系: 音程が揺れている", $"側帯波 {Db(side / 0.2):F0} dB");

        // トレモロ: 速さ。最大は 90ms 周期
        var tr = Through(With(new Tremolo(), 1, 0, 1), Sine(1000, 0.3, 2));
        var env = Enumerable.Range(0, tr.Length / 48).Select(i => Rms(tr, i * 48, i * 48 + 48)).ToArray();
        double mean = env.Average();
        int cross = Enumerable.Range(1, env.Length - 1).Count(i => env[i - 1] < mean && env[i] >= mean);
        Check(Math.Abs(cross / 2.0 - 1000 / 90.0) < 0.8 && env.Min() < 0.08 * env.Max(), "TR 系: 最速 90ms 周期、DEPTH 最大で無音まで下がる", $"{cross / 2.0:F1} Hz");

        // フランジャー: 止めた状態の櫛の間隔 = 1/遅れ。MANUAL 0 で 1ms → 1kHz ごと
        var bf = Impulse(With(new Flanger(), 0, 0, 0, 0.8), 0.3);
        double peak = (Spec(bf, 1000) + Spec(bf, 2000)) / 2, dip = (Spec(bf, 500) + Spec(bf, 1500)) / 2;
        Check(Db(peak / dip) > 12, "BF 系: 1kHz 間隔の櫛形", $"山と谷の差 {Db(peak / dip):F0} dB");
    }

    static float[] Impulse(Pedal p, double sec)
    {
        // 踏んだ直後の 8ms フェードを避けて鳴らし、インパルス以降だけを返す
        var x = new float[(int)((sec + 0.02) * Sr)];
        x[960] = 0.5f;
        return Through(p, x)[960..].Select(v => v * 2).ToArray();
    }
    static double Spec(float[] h, double hz)
    {
        Complex s = 0;
        for (int i = 0; i < h.Length; i++) s += h[i] * Complex.FromPolarCoordinates(1, -2 * Math.PI * hz * i / Sr);
        return s.Magnitude;
    }

    // ---------------------------------------------------------------- 強弱・フィルター・オクターブ

    static void Dynamics()
    {
        Console.WriteLine("ダイナミクス・フィルター:");
        double Range(Pedal p) => Db(Rms(Through(p, Sine(440, 0.4)), Sr / 2) / Rms(Through(p, Sine(440, 0.02)), Sr / 2));
        double cs = Range(With(new Compressor(), 0.5, 0.5, 0.3, 0.9)), lim = Range(With(new Compressor(), 0.5, 0.5, 0.3, 0));
        Check(cs < 8 && lim > cs + 5, "CS 系: 強弱の差 26dB を縮める", $"SUSTAIN 大 {cs:F0} dB / 小 {lim:F0} dB");

        var x = Noise(2, 0.0006);
        var tone = Sine(220, 0.2, 2);
        for (int i = 0; i < Sr; i++) x[i] += tone[i];
        var ns = Through(With(new NoiseSuppressor(), 0.45, 0.2), x);
        Check(Db(Rms(ns, Sr / 4, Sr / 2) / Rms(x, Sr / 4, Sr / 2)) > -0.3 && Db(Rms(ns, Sr * 7 / 4) / Rms(x, Sr * 7 / 4)) < -40,
            "NS 系: 弾いている間は素通し、止めたらノイズが消える", $"{Db(Rms(ns, Sr * 7 / 4) / Rms(x, Sr * 7 / 4)):F0} dB");

        double worst = 0;
        double[] band = [100, 200, 400, 800, 1600, 3200];
        for (int b = 0; b < 6; b++)
            foreach (double v in new[] { 0.0, 1 })
            {
                var ge = new GraphicEq();
                ge.Knobs[b].Value = v;
                worst = Math.Max(worst, Math.Abs(Gain(ge, band[b], 0.05) - (v * 30 - 15)));
            }
        var hi = new GraphicEq();
        hi.Knobs[6].Value = 1;
        Check(worst < 0.3 && Gain(hi, 12000, 0.05) > 13 && Math.Abs(Gain(new GraphicEq(), 1000, 0.05)) < 0.05,
            "GE 系: 6 バンド ±15dB、6.4k は棚型、真ん中で素通し", $"最大差 {worst:F2} dB");

        double Peak(double pos)
        {
            var hz = Enumerable.Range(0, 60).Select(i => 250 * Math.Pow(12, i / 59.0)).ToArray();
            var g = hz.Select(f => Gain(With(new Wah(), 2, pos, 0.5), f, 0.001)).ToArray();
            return hz[Array.IndexOf(g, g.Max())];
        }
        double heel = Peak(0), toe = Peak(1);
        Check(Math.Abs(heel / 450 - 1) < 0.06 && Math.Abs(toe / 1600 - 1) < 0.06, "Cry Baby 系: 山が 450Hz〜1.6kHz を動く", $"{heel:F0} → {toe:F0} Hz");
        double soft = 0, loud = 0;
        foreach (var (amp, set) in new (double, Action<double>)[] { (0.02, v => soft = v), (0.4, v => loud = v) })
            set(Db(AmpAt(Through(With(new Wah(), 0, 0, 0.5), Mix(Sine(150, amp), Sine(1500, amp * 0.1))), 1500) / (amp * 0.1)));
        Check(loud > soft + 8, "Cry Baby 系: 強く弾くと開く(自動)", $"1.5kHz が {soft:F0} → {loud:F0} dB");

        foreach (double f in new[] { 82.4, 146.8, 330 })
        {
            var o1 = Through(With(new Octave(), 0, 1, 0), Guitar(f));
            var o2 = Through(With(new Octave(), 1, 0, 0), Guitar(f));
            double a = Db(AmpAt(o1, f / 2) / AmpAt(o1, f)), b = Db(AmpAt(o2, f / 4) / Math.Max(AmpAt(o2, f), AmpAt(o2, f / 2)));
            Check(a > 6 && b > 6, $"OC 系: {f:F0}Hz の 1・2 オクターブ下", $"基音より +{a:F0} / +{b:F0} dB");
        }
    }

    static float[] Mix(float[] a, float[] b) => a.Zip(b, (x, y) => x + y).ToArray();
    static float[] Guitar(double f) => Mix(Mix(Sine(f, 0.2), Sine(2 * f, 0.1)), Sine(3 * f, 0.06));

    // ---------------------------------------------------------------- 空間系

    static void Space()
    {
        Console.WriteLine("空間系:");
        int FirstEcho(float[] h, int from) { double m = h.Skip(from).Max(v => Math.Abs(v)); return Array.FindIndex(h, from, v => Math.Abs(v) > 0.7 * m); }
        foreach (var (mode, ms) in new[] { (0, 50), (1, 200), (2, 800) })
        {
            var h = Impulse(With(new DigitalDelay(), 1, 0, 1, mode), 1.2);
            double t = FirstEcho(h, 200) * 1000.0 / Sr;
            Check(Math.Abs(t - ms) < 2, $"DD 系: モード {"SML"[mode]} の最大 {ms}ms", $"{t:F1} ms");
        }
        var dm = Impulse(With(new AnalogDelay(), 1, 1, 0.5), 1.0);
        double dt = FirstEcho(dm, 400) * 1000.0 / Sr;
        double Bright(int k) { int c = (int)(0.3 * k * Sr); var s = dm[(c - 400)..(c + 2000)]; return Spec(s, 2500) / Spec(s, 400); }
        Check(Math.Abs(dt - 300) < 3 && Bright(2) < 0.75 * Bright(1), "DM 系: 最大 300ms、繰り返すほど暗くなる", $"{dt:F1} ms / 高域の比 {Bright(1):F2} → {Bright(2):F2}");
        // 発振させても、ボードの出口で 1.0 を超えない
        var board = new PedalBoard();
        With(board.Find("dm"), 0.5, 1, 1).On = true;
        board.Configure(Sr);
        double peak = 0;
        var src = Mix(Sine(220, 0.5, 5), new float[5 * Sr]);
        for (int i = 0; i + 480 <= src.Length; i += 480)
        {
            float[] l = src[i..(i + 480)], r = new float[480];
            board.Process(l, r, 480);
            peak = Math.Max(peak, Math.Max(l.Max(Math.Abs), r.Max(Math.Abs)));
        }
        Check(peak is > 0.5 and <= 1.0, "INTENSITY 最大で発振しても出口で止まる", $"ピーク {peak:F2}");

        foreach (int mode in new[] { 0, 1, 2 })
        {
            double Decay(double time)
            {
                var h = Impulse(With(new Reverb(), 1, 0.7, time, mode), 3);
                double a = Rms(h, Sr * 3 / 10, Sr * 6 / 10), b = Rms(h, Sr * 9 / 10, Sr * 12 / 10);
                return 60 / (Db(a / b) / 0.6);     // 60dB 下がるまでの秒数
            }
            double s = Decay(0.3), g = Decay(0.9);
            Check(s is > 0.2 and < 2.5 && g > 1.5 * s && g < 9, $"リバーブ {new Reverb().Knobs[3].Choices[mode]}: TIME で残響が延び、必ず減衰する", $"{s:F1} → {g:F1} 秒");
        }
        var right = new float[Sr];
        var left = Through(With(new Reverb(), 1, 0.5, 0.5, 2), Noise(1, 0.1), Sr, right);
        double cor = left.Zip(right, (a, b) => (double)a * b).Sum() / (Rms(left) * Rms(right) * Sr);
        Check(cor < 0.95, "リバーブがステレオに広がる", $"左右の相関 {cor:F2}");
    }

    // ---------------------------------------------------------------- ボード全体

    static void Board()
    {
        Console.WriteLine("ボード全体:");
        int bad = 0;
        foreach (int sr in new[] { 44100, 48000, 96000 })
            foreach (var make in new PedalBoard().All.Select(p => p.Id))
                foreach (double v in new[] { 0.0, 1.0 })
                {
                    var p = new PedalBoard().Find(make);
                    if (p is AmpPedal) continue;
                    foreach (var k in p.Knobs) k.Value = v * 9;
                    var y = Through(p, Mix(DemoPhrase.Render()[..sr], new float[sr]), sr);
                    if (y.Any(s => !float.IsFinite(s) || Math.Abs(s) > 60)) { bad++; Console.WriteLine($"    {p.Name} {sr}Hz つまみ {v}: 異常値"); }
                }
        Check(bad == 0, "全機種×つまみ両端×3 サンプルレートで壊れない");

        // プリセットは実際の順番でつなぎ、音量のばらつきと処理時間を見る
        var dry = DemoPhrase.Render();
        double slow = 0;
        var loud = new List<double>();
        foreach (var preset in PedalBoard.Presets)
        {
            var b = new PedalBoard();
            b.Configure(DemoPhrase.SampleRate);
            b.Apply(preset);
            var o = new float[dry.Length];
            var sw = Stopwatch.StartNew();
            for (int i = 0; i + 441 <= dry.Length; i += 441)
            {
                float[] l = dry[i..(i + 441)], r = new float[441];
                b.Process(l, r, 441);
                l.CopyTo(o, i);
            }
            slow = Math.Max(slow, sw.Elapsed.TotalSeconds / (dry.Length / (double)DemoPhrase.SampleRate));
            loud.Add(Db(Rms(o)));
            Console.WriteLine($"    {preset.Name}: {Db(Rms(o)):F1} dBFS ピーク {o.Max(Math.Abs):F2}");
        }
        Check(loud.Max() - loud.Min() < 12, "プリセット間の音量差", $"{loud.Max() - loud.Min():F1} dB");
        Check(slow < 0.25, "処理時間に余裕がある", $"最も重いプリセットで実時間の {slow * 100:F1}%");

        // 踏み替えで「ブツッ」と鳴らないか: 正弦波の 1 サンプルの変化量が大きく跳ねない
        var pb = new PedalBoard();
        pb.Configure(Sr);
        var ge = pb.Find("ge");
        ge.Knobs[7].Value = 0;     // -15dB
        var s2 = Sine(220, 0.5, 1);
        float last = 0;
        double jump = 0;
        for (int i = 0; i + 480 <= s2.Length; i += 480)
        {
            ge.On = i / 4800 % 2 == 1;
            float[] l = s2[i..(i + 480)], r = new float[480];
            pb.Process(l, r, 480);
            foreach (float v in l) { jump = Math.Max(jump, Math.Abs(v - last)); last = v; }
        }
        Check(jump < 0.02, "踏み替えでプチッと鳴らない", $"最大の段差 {jump:F3}(正弦波そのものは 0.014)");

        // 保存と復元
        var a1 = new PedalBoard();
        a1.Find("ts").On = true;
        a1.Find("ts").Knobs[0].Value = 0.83;
        a1.Move(a1.Find("rv"), -1);
        a1.SetInput(6);
        var json = System.Text.Json.JsonSerializer.Serialize(a1.Capture());
        var a2 = new PedalBoard();
        a2.Apply(System.Text.Json.JsonSerializer.Deserialize<BoardState>(json)!);
        Check(a2.Find("ts").On && a2.Find("ts").Knobs[0].Value == 0.83 && a2.InputDb == 6 &&
              a2.Chain.Select(p => p.Id).SequenceEqual(a1.Chain.Select(p => p.Id)), "保存した状態に戻る");
        a2.Apply(new BoardState { Order = ["rv", "なし", "ts", "ts"], Knobs = new() { ["ts"] = [double.NaN, 5, -3], ["ds"] = [1] } });
        Check(a2.Chain.Count == a2.All.Length && a2.Chain.Distinct().Count() == a2.All.Length &&
              a2.Find("ts").Knobs.All(k => k.Value is >= 0 and <= 1), "壊れた保存内容でも全機種がそろう");
    }
}
