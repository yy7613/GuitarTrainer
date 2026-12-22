namespace GuitarTrainer.Core.Analysis;

/// <summary>スケール。Intervals は主音からの半音数。</summary>
public sealed record ScaleDef(string Id, string Name, int[] Intervals, bool Minor)
{
    public bool Contains(int tonic, int midi) => Intervals.Contains(MusicKey.Mod12(midi - tonic));
}

public static class Scales
{
    public static readonly ScaleDef Major = new("major", "メジャー", [0, 2, 4, 5, 7, 9, 11], false);
    public static readonly ScaleDef Minor = new("minor", "ナチュラルマイナー", [0, 2, 3, 5, 7, 8, 10], true);
    public static readonly ScaleDef HarmonicMinor = new("hminor", "ハーモニックマイナー", [0, 2, 3, 5, 7, 8, 11], true);
    public static readonly ScaleDef Dorian = new("dorian", "ドリアン", [0, 2, 3, 5, 7, 9, 10], true);
    public static readonly ScaleDef Mixolydian = new("mixo", "ミクソリディアン", [0, 2, 4, 5, 7, 9, 10], false);
    public static readonly ScaleDef MajorPenta = new("majpenta", "メジャーペンタ", [0, 2, 4, 7, 9], false);
    public static readonly ScaleDef MinorPenta = new("minpenta", "マイナーペンタ", [0, 3, 5, 7, 10], true);
    public static readonly ScaleDef Blues = new("blues", "ブルース", [0, 3, 5, 6, 7, 10], true);

    public static readonly ScaleDef[] All =
        [Major, Minor, HarmonicMinor, Dorian, Mixolydian, MajorPenta, MinorPenta, Blues];

    public static ScaleDef? Find(string? id) => All.FirstOrDefault(s => s.Id == id);
}

/// <summary>調。Tonic は 0=C … 11=B。</summary>
public readonly record struct MusicKey(int Tonic, bool Minor)
{
    static readonly string[] Sharp = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
    static readonly string[] Flat = ["C", "Db", "D", "Eb", "E", "F", "Gb", "G", "Ab", "A", "Bb", "B"];
    static readonly string[] DegreeNames = ["1", "b2", "2", "b3", "3", "4", "b5", "5", "b6", "6", "b7", "7"];

    public static int Mod12(int x) => (x % 12 + 12) % 12;

    /// <summary>調号がフラット系か(F, Bb, Eb, Ab, Db メジャーと、その平行調)。</summary>
    public bool UsesFlats => Mod12(Minor ? Tonic + 3 : Tonic) is 5 or 10 or 3 or 8 or 1;

    /// <summary>譜面で使う綴り。例: F メジャーの 10 は A# ではなく Bb。</summary>
    public string Spell(int midiOrPc) => (UsesFlats ? Flat : Sharp)[Mod12(midiOrPc)];
    public string SpellNote(int midi) => Spell(midi) + (midi / 12 - 1);
    public string Degree(int midi) => DegreeNames[Mod12(midi - Tonic)];

    public ScaleDef Scale => Minor ? Scales.Minor : Scales.Major;
    public MusicKey Transpose(int semitones) => this with { Tonic = Mod12(Tonic + semitones) };
    public string Label => Spell(Tonic) + (Minor ? " マイナー" : " メジャー");
}

/// <summary>同じ調が続く区間(転調のある曲は複数になる)。</summary>
public sealed class KeySegment
{
    public double Start { get; set; }
    public double End { get; set; }
    public int Tonic { get; set; }
    public bool Minor { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public MusicKey Key => new(Tonic, Minor);
}

/// <summary>
/// コードとメロディーから調を推定する。12 音の使用量を Krumhansl-Kessler の調プロファイル
/// (24 調)と比べ、Viterbi で曲全体の転調位置まで決める。
/// </summary>
public static class KeyEstimator
{
    static readonly double[] MajorProfile = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    static readonly double[] MinorProfile = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    const double Window = 4.0;       // 秒
    const int Smooth = 2;            // 前後の窓も足して 20 秒ぶんで見る
    const double MinSegment = 16.0;  // これより短い転調は認めない
    const double SwitchCost = 1.6;   // 転調とみなすのに必要な相関の積み上げ

    public static List<KeySegment> Estimate(
        IReadOnlyList<ChordSegment> chords, IReadOnlyList<NoteEvent> notes, double duration)
    {
        if (chords.Count == 0 && notes.Count == 0) return [];
        int W = Math.Max(1, (int)Math.Ceiling(duration / Window));
        var hist = new double[W][];
        for (int w = 0; w < W; w++) hist[w] = new double[12];

        void Add(int pc, double a, double b, double weight)
        {
            for (int w = Math.Max(0, (int)(a / Window)); w < W && w * Window < b; w++)
                hist[w][MusicKey.Mod12(pc)] += weight *
                    Math.Max(0, Math.Min(b, (w + 1) * Window) - Math.Max(a, w * Window));
        }
        foreach (var c in chords)
        {
            Add(c.Root, c.Start, c.End, 1.0);
            Add(c.Root + (ChordShapes.IsMinor(c.Quality) ? 3 : 4), c.Start, c.End, 0.6);
            Add(c.Root + 7, c.Start, c.End, 0.6);
        }
        foreach (var n in notes) Add(n.Midi, n.T, n.T + n.D, 1.0);

        // ---- 窓ごとの 24 調との相関 → Viterbi
        var cost = new double[24];
        var back = new int[W][];
        for (int w = 0; w < W; w++)
        {
            var h = new double[12];
            for (int k = Math.Max(0, w - Smooth); k <= Math.Min(W - 1, w + Smooth); k++)
                for (int p = 0; p < 12; p++) h[p] += hist[k][p];
            back[w] = new int[24];
            var next = new double[24];
            for (int s = 0; s < 24; s++)
            {
                double best = cost[s];
                back[w][s] = s;
                for (int q = 0; w > 0 && q < 24; q++)
                {
                    // 近い調(C と Am、C と G)は使う音がほぼ同じで取り違えやすい。細かく行き来させない
                    double c = cost[q] - (Close(q, s) ? 3 : 1) * SwitchCost;
                    if (q != s && c > best) { best = c; back[w][s] = q; }
                }
                next[s] = best + Correlate(h, s / 2, s % 2 == 1);
            }
            cost = next;
        }

        var path = new int[W];
        int cur = Array.IndexOf(cost, cost.Max());
        for (int w = W - 1; w >= 0; w--) { path[w] = cur; cur = back[w][cur]; }

        var result = new List<KeySegment>();
        for (int w = 0; w < W; w++)
        {
            double end = Math.Min(duration, (w + 1) * Window);
            if (w > 0 && path[w] == path[w - 1]) result[^1].End = end;
            else result.Add(new KeySegment
            {
                Start = w * Window, End = end, Tonic = path[w] / 2, Minor = path[w] % 2 == 1,
            });
        }
        // 短い区間(曲の終わりの余韻など)は転調とみなさず、隣に吸収する
        for (int i = result.Count - 1; i >= 0 && result.Count > 1; i--)
        {
            if (result[i].End - result[i].Start >= MinSegment) continue;
            if (i > 0) result[i - 1].End = result[i].End;
            else result[1].Start = result[0].Start;
            result.RemoveAt(i);
        }
        for (int i = result.Count - 1; i > 0; i--)
            if (result[i].Key == result[i - 1].Key) { result[i - 1].End = result[i].End; result.RemoveAt(i); }
        return result;
    }

    /// <summary>音階の 7 音のうち 6 音以上が共通か(平行調・属調・下属調とその平行調)。</summary>
    static bool Close(int a, int b)
    {
        static int MajorTonic(int s) => s % 2 == 0 ? s / 2 : s / 2 + 3;
        return MusicKey.Mod12(MajorTonic(a) - MajorTonic(b)) is 0 or 5 or 7;
    }

    static double Correlate(double[] h, int tonic, bool minor)
    {
        var p = minor ? MinorProfile : MajorProfile;
        double mh = h.Average(), mp = p.Average(), sxy = 0, sxx = 0, syy = 0;
        for (int i = 0; i < 12; i++)
        {
            double x = h[(tonic + i) % 12] - mh, y = p[i] - mp;
            sxy += x * y; sxx += x * x; syy += y * y;
        }
        if (sxx < 1e-12) return 0;
        // プロファイルだけだと主調と属調(Eb と Bb)を迷うので、音階に収まる割合も足す
        var scale = minor ? Scales.Minor : Scales.Major;
        double inScale = scale.Intervals.Sum(i => h[(tonic + i) % 12]) / h.Sum();
        return sxy / Math.Sqrt(sxx * syy) + 1.5 * inScale;
    }
}

/// <summary>譜面の移調。音源側は Player.PitchSemitones で同じだけ動かす。</summary>
public static class Transposer
{
    /// <summary>
    /// 半音 <paramref name="shift"/> だけ移調した譜面を作る(元データは変更しない)。
    /// 運指は「元と同じ弦で、同じ形のまま横にずらす」を優先し、指板に収まらない所だけ組み直す。
    /// </summary>
    public static AnalysisResult Apply(AnalysisResult a, int shift)
    {
        if (shift == 0) return a;
        var notes = a.Notes.Select(n =>
        {
            int m = n.Midi + shift;
            if (m < MusicNames.GuitarLow) m += 12;
            if (m > MusicNames.GuitarHigh) m -= 12;
            return new NoteEvent { T = n.T, D = n.D, Midi = m };
        }).ToList();
        FretboardMapper.Assign(notes, new FingeringHint { Reference = a.Notes });

        var r = a.CloneShallow();
        r.Notes = notes;
        r.Keys = [.. a.Keys.Select(k => new KeySegment
        {
            Start = k.Start, End = k.End, Minor = k.Minor, Tonic = MusicKey.Mod12(k.Tonic + shift),
        })];
        r.Chords = [.. a.Chords.Select(c =>
        {
            int root = MusicKey.Mod12(c.Root + shift);
            return new ChordSegment
            {
                Start = c.Start, End = c.End, Root = root, Quality = c.Quality,
                Frets = ChordShapes.ShapeFor(root, c.Quality),
            };
        })];
        r.Respell();
        return r;
    }
}
