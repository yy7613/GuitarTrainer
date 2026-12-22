using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;
using NAudio.Wave;

/// <summary>
/// 正解既知の合成演奏を 12 キー×音域で解析し、採譜と運指の精度を測るベンチ。
/// 「C メジャーでは良いがキーを変えると崩れる」を数値で見つけるためのもの。
/// </summary>
static class Bench
{
    const int Sr = 44100;

    public enum Backing { None, Strum, Band }

    public sealed record Case(string Name, int[] Midis, double Gap, Backing Backing, bool Guitar,
                              AmpPreset Amp = AmpPreset.Off, bool Voice = false);

    /// <summary>C 基準のフレーズ。各キーへは半音ずつ平行移動して使う。</summary>
    public static readonly Case[] Cases =
    [
        new("ドレミ(中音域)",       [60, 62, 64, 65, 67, 69, 71, 72, 71, 69, 67, 65, 64, 62, 60], 0.35, Backing.None, false),
        new("短調リード(高音域)",   [72, 75, 77, 79, 82, 79, 77, 75, 72, 70, 72, 75, 79, 77, 75, 72], 0.28, Backing.None, false),
        new("同音連打",             [64, 64, 64, 64, 67, 67, 67, 67, 65, 65, 65, 65, 60, 60, 60, 60], 0.30, Backing.None, false),
        new("低音リフ(5・6弦)",     [40, 40, 43, 45, 40, 47, 45, 43, 40, 40, 43, 46, 45, 43, 40, 40], 0.28, Backing.None, true),
        new("伴奏つきメロディー",   [72, 76, 79, 76, 74, 71, 74, 79, 76, 72, 69, 72, 77, 81, 77, 72], 0.60, Backing.Strum, false),
        new("歌+バンド(ドラム・ベース)", [67, 69, 72, 72, 71, 67, 74, 71, 72, 69, 67, 64, 65, 69, 72, 69], 0.45, Backing.Band, false, Voice: true),
        new("歪みリフ(5・6弦)",     [40, 40, 43, 45, 40, 47, 45, 43, 40, 40, 43, 46, 45, 43, 40, 40], 0.28, Backing.None, true, AmpPreset.Metal),
        new("歪みリード(高音域)",   [69, 72, 74, 76, 79, 76, 74, 72, 69, 67, 69, 72, 76, 74, 72, 69], 0.24, Backing.None, true, AmpPreset.Lead),
    ];

    /// <summary>しきい値調整に使わない検証用。乱数で作ったフレーズ(シード固定)。</summary>
    public static readonly Case[] Holdout = MakeHoldout();

    static Case[] MakeHoldout()
    {
        var rng = new Random(20261);
        int[] major = [0, 2, 4, 5, 7, 9, 11];
        int[] Walk(int low, int span, int n)
        {
            var scale = Enumerable.Range(low, span + 1).Where(m => major.Contains(m % 12)).ToArray();
            var r = new int[n];
            int at = scale.Length / 2;
            for (int i = 0; i < n; i++)
            {
                r[i] = scale[at];
                at = Math.Clamp(at + rng.Next(-3, 4), 0, scale.Length - 1);
            }
            return r;
        }
        return
        [
            new("[検証] クリーン全音域",   Walk(45, 26, 24), 0.26, Backing.None, true),
            new("[検証] 歪み低音",         Walk(40, 14, 24), 0.24, Backing.None, true, AmpPreset.Crunch),
            new("[検証] 歪みリード",       Walk(62, 17, 24), 0.22, Backing.None, true, AmpPreset.Lead),
            new("[検証] 弾き語り",         Walk(60, 14, 24), 0.42, Backing.Strum, false, Voice: true),
            new("[検証] 歌+バンド",       Walk(62, 14, 24), 0.38, Backing.Band, false, Voice: true),
        ];
    }

    static readonly (int Root, string Q)[] BackingChords = [(0, "maj"), (7, "maj"), (9, "min"), (5, "maj")];

    public static string Render(Case c, int shift, double cents = 0)
    {
        double total = c.Midis.Length * c.Gap + 1.5;
        var mix = new float[(int)(Sr * total)];
        void Add(double midi, double t, double dur, float level)
        {
            var p = DemoSong.RenderPluck(MusicNames.MidiToHz(midi + cents / 100), dur);
            int a = (int)(t * Sr);
            for (int i = 0; i < p.Length && a + i < mix.Length; i++) mix[a + i] += p[i] * level;
        }
        for (int i = 0; i < c.Midis.Length; i++)
            if (c.Voice) AddVoice(mix, c.Midis[i] + shift + cents / 100, 0.5 + i * c.Gap, c.Gap * 0.92, 0.45);
            else Add(c.Midis[i] + shift, 0.5 + i * c.Gap, c.Gap * 0.95, 0.6f);
        if (c.Amp != AmpPreset.Off)
        {
            var amp = new AmpSim();
            amp.Configure(Sr);
            amp.Preset = c.Amp;
            amp.Process(mix, mix.Length);
        }
        if (c.Backing == Backing.Band)
        {
            var rng = new Random(5);
            for (int i = 0; i * c.Gap / 2 < c.Midis.Length * c.Gap; i++)
            {
                // 偶数=ハイハット、4 の倍数=キック/スネア、拍頭=ベース
                double t = 0.5 + i * c.Gap / 2;
                int a = (int)(t * Sr);
                for (int k = 0; k < 1500 && a + k < mix.Length; k++)
                    mix[a + k] += (float)((rng.NextDouble() - 0.5) * 0.4 * Math.Exp(-k / 300.0));
                if (i % 4 == 0)
                    for (int k = 0; k < 6000 && a + k < mix.Length; k++)
                        mix[a + k] += (float)(i % 8 == 0
                            ? 0.7 * Math.Sin(2 * Math.PI * (50 + 60 * Math.Exp(-k / 800.0)) * k / Sr) * Math.Exp(-k / 2000.0)
                            : (rng.NextDouble() - 0.5) * 0.8 * Math.Exp(-k / 1200.0));
                if (i % 2 == 0)
                    Add(MusicNames.OpenStrings[0] + (BackingChords[i / 8 % 4].Root + shift + 24 - 4) % 12, t, c.Gap * 0.9, 0.4f);
            }
        }
        if (c.Backing != Backing.None)
            for (int b = 0; b * 4 < c.Midis.Length; b++)
            {
                var (root, q) = BackingChords[b % 4];
                var frets = ChordShapes.ShapeFor(((root + shift) % 12 + 12) % 12, q);
                for (int s = 0; s < 6; s++)
                    if (frets[s] >= 0)
                    {
                        Add(MusicNames.OpenStrings[s] + frets[s], 0.5 + b * 4 * c.Gap + 0.012 * s, c.Gap * 3.8, 0.28f);
                        Add(MusicNames.OpenStrings[s] + frets[s], 0.5 + (b * 4 + 2) * c.Gap + 0.012 * s, c.Gap * 1.8, 0.2f);
                    }
            }
        float peak = mix.Max(Math.Abs);
        for (int i = 0; i < mix.Length; i++) mix[i] *= 0.85f / peak;
        var path = Path.Combine(Path.GetTempPath(), $"gt_bench_{Guid.NewGuid():N}.wav");
        using (var w = new WaveFileWriter(path, new WaveFormat(Sr, 16, 1)))
            w.WriteSamples(mix, 0, mix.Length);
        return path;
    }

    /// <summary>歌声風: 倍音が 1/h で減り、立ち上がりが緩く、±25 セントのビブラートがかかる持続音。</summary>
    static void AddVoice(float[] mix, double midi, double t, double dur, double level)
    {
        int a = (int)(t * Sr), n = (int)(dur * Sr);
        double phase = 0;
        for (int i = 0; i < n && a + i < mix.Length; i++)
        {
            double sec = (double)i / Sr;
            phase += 2 * Math.PI * MusicNames.MidiToHz(midi + 0.25 * Math.Sin(2 * Math.PI * 5.5 * sec)) / Sr;
            double v = 0;
            for (int h = 1; h <= 8; h++) v += Math.Sin(phase * h) / h;
            double env = Math.Min(1, Math.Min(sec / 0.04, (dur - sec) / 0.04));
            mix[a + i] += (float)(v * level * 0.5 * env);
        }
    }

    /// <summary>音高一致かつ開始 ±80ms を正解とする F 値。</summary>
    public static double FScore(int[] truth, double gap, List<NoteEvent> got)
    {
        var used = new bool[got.Count];
        int hit = 0;
        for (int i = 0; i < truth.Length; i++)
        {
            double t = 0.5 + i * gap;
            int best = -1;
            for (int j = 0; j < got.Count; j++)
                if (!used[j] && got[j].Midi == truth[i] && Math.Abs(got[j].T - t) <= 0.08 &&
                    (best < 0 || Math.Abs(got[j].T - t) < Math.Abs(got[best].T - t))) best = j;
            if (best >= 0) { used[best] = true; hit++; }
        }
        return got.Count == 0 ? 0 : 2.0 * hit / (truth.Length + got.Count);
    }

    public static int Run(string part)
    {
        if (part is "all" or "fingering") Fingering();
        if (part is "all" or "tune-cases") Transcription(Cases);
        if (part is "all" or "holdout") Transcription(Holdout);
        return 0;
    }

    static void Transcription(Case[] cases)
    {
        Console.WriteLine("== 採譜 F 値(音高+開始±80ms) キーごと 0..+11 半音");
        foreach (var c in cases)
        {
            var fs = new double[12];
            var chord = new double[12];
            var key = new bool[12];
            Parallel.For(0, 12, new ParallelOptions { MaxDegreeOfParallelism = 4 }, k =>
            {
                int s = Fit(c, k);
                var path = Render(c, s);
                var r = Analyze(path, c);
                fs[k] = FScore([.. c.Midis.Select(m => m + s)], c.Gap, r.Notes);
                File.Delete(path);
                chord[k] = ChordAccuracy(c, s, r);
                key[k] = r.KeyAt(r.Duration / 2) is { } got && got.Scale.Intervals.Select(i => (i + got.Tonic) % 12).Order()
                    .SequenceEqual(Scales.Major.Intervals.Select(i => (i + s + 120) % 12).Order());
            });
            Console.WriteLine($"  平均 {fs.Average():F2} 最低 {fs.Min():F2}  {c.Name}  [{string.Join(" ", fs.Select(f => f.ToString("F2")))}]" +
                (c.Backing == Backing.None ? "" : $"\n      コード正解率 平均 {chord.Average():P0} 最低 {chord.Min():P0} / 調号の正解 {key.Count(x => x)}/12"));
        }

        Console.WriteLine("== チューニングずれ(+35 / -40 セント)の採譜 F 値");
        foreach (double cents in new[] { 35.0, -40.0 })
        {
            var c = Cases[0];
            var path = Render(c, 0, cents);
            Console.WriteLine($"  {cents:+0;-0}c: {FScore(c.Midis, c.Gap, Analyze(path, c).Notes):F2}");
            File.Delete(path);
        }

    }

    static void Fingering()
    {
        Console.WriteLine("== 運指: 半音ずつ上げたとき、元の形をそのまま平行移動できた音の割合 / ポジション移動回数");
        foreach (var c in Cases.Where(c => c.Amp == AmpPreset.Off && c.Name != "同音連打"))
        {
            var basis = new AnalysisResult { Notes = Notes(c, 0), Duration = 60 };
            FretboardMapper.Assign(basis.Notes);
            var line = new List<string>();
            foreach (int k in (int[])[-5, -4, -3, -2, -1, 1, 2, 3, 4, 5, 6])
            {
                var n = Transposer.Apply(basis, k).Notes;
                int same = n.Zip(basis.Notes).Count(p => p.First.StringIndex == p.Second.StringIndex &&
                                                         p.First.Fret == p.Second.Fret + k);
                line.Add($"{k:+0;-0}:{100 * same / n.Count}%/{FretboardMapper.Segments(n).Count - 1}");
            }
            Console.WriteLine($"  {c.Name}: 元 {FretboardMapper.Segments(basis.Notes).Count - 1} 回 → {string.Join("  ", line)}");
        }
    }

    /// <summary>伴奏のコード(4 音ごとに C G Am F)と一致した時間の割合。</summary>
    static double ChordAccuracy(Case c, int shift, AnalysisResult r)
    {
        int ok = 0, n = 0;
        for (double t = 0.7; t < 0.5 + c.Midis.Length * c.Gap - 0.2; t += 0.1, n++)
        {
            var (root, q) = BackingChords[(int)((t - 0.5) / (4 * c.Gap)) % 4];
            if (r.Chords.Any(x => x.Start <= t && t < x.End && x.Quality == q && x.Root == MusicKey.Mod12(root + shift))) ok++;
        }
        return (double)ok / n;
    }

    public static double Score(Case c, int key)
    {
        int s = Fit(c, key);
        var path = Render(c, s);
        try { return FScore([.. c.Midis.Select(m => m + s)], c.Gap, Analyze(path, c).Notes); }
        finally { File.Delete(path); }
    }

    /// <summary>1 ケースの正解と検出を並べて表示(しきい値調整・不具合調査用)。</summary>
    public static int Detail(int index, int key)
    {
        var c = index < Cases.Length ? Cases[index] : Holdout[index - Cases.Length];
        int s = Fit(c, key);
        var path = Render(c, s);
        var got = Analyze(path, c).Notes;
        File.Delete(path);
        Console.WriteLine($"{c.Name} +{key}: F={FScore([.. c.Midis.Select(m => m + s)], c.Gap, got):F2}");
        Console.WriteLine("正解: " + string.Join(" ", c.Midis.Select((m, i) => $"{0.5 + i * c.Gap:F2}:{MusicNames.NoteName(m + s)}")));
        Console.WriteLine("検出: " + string.Join(" ", got.Select(n => $"{n.T:F2}:{MusicNames.NoteName(n.Midi)}({n.D:F2})")));
        return 0;
    }

    /// <summary>最高音が 1 弦 19f を超えるキーでは 1 オクターブ下で弾く。</summary>
    static int Fit(Case c, int k) => c.Midis.Max() + k > MusicNames.GuitarHigh ? k - 12 : k;

    static AnalysisResult Analyze(string path, Case c) => SongAnalyzer.Analyze(path,
        target: c.Guitar ? TranscribeTarget.Guitar : TranscribeTarget.Melody);

    static List<NoteEvent> Notes(Case c, int k) =>
        [.. c.Midis.Select((m, i) => new NoteEvent { T = 0.5 + i * c.Gap, D = c.Gap * 0.8, Midi = m + k })];
}
