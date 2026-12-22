namespace GuitarTrainer.Core.Analysis;

/// <summary>同じポジション(人差し指のフレット)が続く区間。First/Last はノート index。</summary>
public readonly record struct PositionSegment(int Hand, int First, int Last, double Start, double End)
{
    /// <summary>小指のフレット。</summary>
    public int Pinky => Hand + 3;
}

/// <summary>運指 DP への希望。すべて「コストを足す」だけなので、弾けない配置にはならない。</summary>
public sealed class FingeringHint
{
    /// <summary>この運指(同じ長さ)と同じ弦を使う。移調で形を保つために使う。</summary>
    public IReadOnlyList<NoteEvent>? Reference { get; init; }
    /// <summary>この付近のポジションに留まる(0=指定なし)。</summary>
    public int PreferHand { get; init; }
    public bool AvoidOpen { get; init; }
    /// <summary>弦とフレットは指定済み。手の位置(指)だけを決める。</summary>
    public bool KeepFrets { get; init; }
}

/// <summary>
/// 運指 DP。人差し指のフレット(=ポジション)を状態に持ち、小指までの 4 フレット内で
/// 弦・フレット・指を決める。現実の演奏に合わせたコスト設計:
///   - ポジション移動が最も重い。音符の間隔が短いほど高く、休符や長い音の後は安い
///     (移動はフレーズの切れ目で起きる)
///   - 弦の移動は軽い(左手はほぼ動かず、右手の仕事)
///   - 同じ音が続くときは同じ場所で弾く
///   - 開放弦は低いポジションでは歓迎、高いポジションでは押弦で取る
///   - 12 フレットより上は控えめに避ける
/// </summary>
public static class FretboardMapper
{
    /// <summary>小指(人差し指+3)が最終フレットに収まる人差し指の上限。</summary>
    public const int MaxHand = MusicNames.MaxFret - 3;

    readonly record struct Position(int String, int Fret, int Hand);

    public static void Assign(List<NoteEvent> notes, FingeringHint? hint = null)
    {
        if (notes.Count == 0) return;
        var open = MusicNames.OpenStrings;

        var cands = new List<Position>[notes.Count];
        for (int i = 0; i < notes.Count; i++)
        {
            cands[i] = [];
            for (int s = 0; s < 6; s++)
            {
                int f = notes[i].Midi - open[s];
                if (f < 0 || f > MusicNames.MaxFret) continue;
                if (hint?.KeepFrets == true && s != notes[i].StringIndex) continue;

                if (f == 0)
                {
                    // 開放弦でも手の位置は失われない。全ポジションを候補に残すことで
                    // 「高い位置→開放弦→高い位置」の不要な往復を防ぐ。
                    for (int hand = 1; hand <= MaxHand; hand++)
                        cands[i].Add(new Position(s, f, hand));
                }
                else
                {
                    // 人差し指(hand)から小指(hand+3)までで届く手の位置。
                    for (int hand = Math.Max(1, f - 3); hand <= Math.Min(f, MaxHand); hand++)
                        cands[i].Add(new Position(s, f, hand));
                }
            }
            if (cands[i].Count == 0)  // 音域クランプ済みなので来ないはずだが保険
            {
                int f = Math.Clamp(notes[i].Midi - open[5], 0, MusicNames.MaxFret);
                cands[i].Add(new Position(5, f, Math.Clamp(f - 2, 1, MaxHand)));
            }
        }

        // ノート単体のコスト
        var reference = hint?.Reference is { } rf && rf.Count == notes.Count ? rf : null;
        double HintCost(Position p, int i)
        {
            if (hint == null) return 0;
            double c = 0;
            if (reference != null && p.String != reference[i].StringIndex) c += 2.0;
            if (hint.PreferHand > 0) c += 0.8 * Math.Max(0, Math.Abs(p.Hand - hint.PreferHand) - 1);
            if (hint.AvoidOpen && p.Fret == 0) c += 5;
            return c;
        }
        static double NoteCost(Position p)
        {
            double c = 0.03 * p.Hand;                 // やや低いポジションを好む
            if (p.Hand > 12) c += 0.12 * (p.Hand - 12);   // 高いほど窮屈(ただし往復するよりは留まる)
            if (p.Fret == 0)
            {
                if (p.Hand > 4) c += 0.5;             // 高いポジションで開放弦を混ぜない
            }
            else
            {
                c += 0.04 * (p.Fret - p.Hand);        // 人差し指基準。小指ほど少し重い
            }
            return c;
        }

        // 遷移コスト(前の音 → この音)
        static double MoveCost(Position prev, Position cur, int prevMidi, int curMidi, double gap)
        {
            double c = 0;
            int shift = Math.Abs(cur.Hand - prev.Hand);
            if (shift > 0)
            {
                // 間隔 0.3 秒を基準に、速いほど高く(最大3倍)、間が空くほど安く(最小1/4)。
                // 1 回あたりの基本コストを距離より重くし、1 回で済む移動を 2 回に分けない。
                double urgency = Math.Clamp(0.3 / gap, 0.25, 3.0);
                c += (1.6 + 0.3 * shift) * urgency;
            }
            c += 0.18 * Math.Abs(cur.String - prev.String);
            if (curMidi == prevMidi && cur.String != prev.String) c += 0.8;   // 同じ音は同じ場所で
            return c;
        }

        var prevCost = cands[0].Select(p => NoteCost(p) + HintCost(p, 0)).ToArray();
        var backs = new int[notes.Count][];
        backs[0] = new int[cands[0].Count];

        for (int i = 1; i < notes.Count; i++)
        {
            double gap = Math.Max(0.03, notes[i].T - notes[i - 1].T);
            int prevMidi = notes[i - 1].Midi, curMidi = notes[i].Midi;
            var cost = new double[cands[i].Count];
            var back = new int[cands[i].Count];
            for (int j = 0; j < cands[i].Count; j++)
            {
                var cur = cands[i][j];
                double best = double.MaxValue;
                int bi = 0;
                for (int k = 0; k < cands[i - 1].Count; k++)
                {
                    double c = prevCost[k] + MoveCost(cands[i - 1][k], cur, prevMidi, curMidi, gap);
                    if (c < best) { best = c; bi = k; }
                }
                cost[j] = best + NoteCost(cur) + HintCost(cur, i);
                back[j] = bi;
            }
            prevCost = cost;
            backs[i] = back;
        }

        int pick = Array.IndexOf(prevCost, prevCost.Min());
        var picks = new int[notes.Count];
        for (int i = notes.Count - 1; i >= 0; i--)
        {
            picks[i] = pick;
            pick = backs[i][pick];
        }
        for (int i = 0; i < notes.Count; i++)
        {
            var p = cands[i][picks[i]];
            notes[i].StringIndex = p.String;
            notes[i].Fret = p.Fret;
            notes[i].Hand = p.Hand;
            notes[i].Name = MusicNames.NoteName(notes[i].Midi);
        }
    }

    /// <summary>弦・フレット・ポジションが整合しているか(hand 無しの旧キャッシュ検出にも使う)。</summary>
    public static bool IsValid(NoteEvent n) =>
        n.StringIndex is >= 0 and <= 5 &&
        n.Fret >= 0 && n.Fret <= MusicNames.MaxFret &&
        n.Midi == MusicNames.OpenStrings[n.StringIndex] + n.Fret &&
        n.Hand >= 1 && n.Hand <= MaxHand &&
        (n.Fret == 0 || (n.Fret >= n.Hand && n.Fret <= n.Hand + 3));

    /// <summary>運指が無い・壊れている譜面(hand を持たない旧キャッシュなど)に運指を付け直す。</summary>
    public static void EnsureAssigned(List<NoteEvent> notes)
    {
        if (notes.Count == 0 || notes.All(IsValid)) return;
        Assign(notes);
    }

    /// <summary>同じポジションが続くノートの区間(ハイウェイの帯・TAB 表示用)。</summary>
    public static List<PositionSegment> Segments(IReadOnlyList<NoteEvent> notes)
    {
        var segs = new List<PositionSegment>();
        int first = 0;
        for (int i = 1; i <= notes.Count; i++)
        {
            if (i < notes.Count && notes[i].Hand == notes[first].Hand) continue;
            var last = notes[i - 1];
            segs.Add(new PositionSegment(notes[first].Hand, first, i - 1,
                                         notes[first].T, last.T + last.D));
            first = i;
        }
        return segs;
    }
}
