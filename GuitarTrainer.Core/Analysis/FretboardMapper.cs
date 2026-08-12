namespace GuitarTrainer.Core.Analysis;

/// <summary>
/// 運指 DP: 4 フレット内に収まる手のポジションを状態として持ち、
/// ポジション移動・弦飛び・ハイポジションを抑えて弦とフレットを決める。
/// </summary>
public static class FretboardMapper
{
    readonly record struct Position(int String, int Fret, int Hand);

    public static void Assign(List<NoteEvent> notes)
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

                if (f == 0)
                {
                    // 開放弦でも現在の手の位置は失われない。各ポジションを候補に
                    // 残すことで「高い位置→開放弦→高い位置」の不要な往復を防ぐ。
                    for (int hand = 1; hand <= MusicNames.MaxFret; hand++)
                        cands[i].Add(new Position(s, f, hand));
                }
                else
                {
                    // 人差し指から小指までの 4 フレット内で届く手の位置。
                    for (int hand = Math.Max(1, f - 3); hand <= f; hand++)
                        cands[i].Add(new Position(s, f, hand));
                }
            }
            if (cands[i].Count == 0)  // 音域クランプ済みなので来ないはずだが保険
            {
                int f = Math.Clamp(notes[i].Midi - open[5], 0, MusicNames.MaxFret);
                cands[i].Add(new Position(5, f, Math.Max(1, f - 2)));
            }
        }

        static double PosCost(Position p) =>
            0.12 * p.Hand + (p.Hand > 12 ? 2.5 : 0.0) +
            (p.Fret > 0 ? 0.06 * (p.Fret - p.Hand) : 0.0);

        var prevCost = cands[0].Select(PosCost).ToArray();
        var backs = new int[notes.Count][];
        backs[0] = new int[cands[0].Count];

        for (int i = 1; i < notes.Count; i++)
        {
            var cost = new double[cands[i].Count];
            var back = new int[cands[i].Count];
            for (int j = 0; j < cands[i].Count; j++)
            {
                var cur = cands[i][j];
                double best = double.MaxValue;
                int bi = 0;
                for (int k = 0; k < cands[i - 1].Count; k++)
                {
                    var prev = cands[i - 1][k];
                    int stringJump = Math.Abs(cur.String - prev.String);
                    double handShift = 1.8 * Math.Abs(cur.Hand - prev.Hand);
                    double stringMove = 0.45 * stringJump +
                        0.18 * Math.Pow(Math.Max(0, stringJump - 2), 2);
                    double fingerMove = cur.Fret == 0 || prev.Fret == 0 ? 0.0 :
                        0.12 * Math.Abs((cur.Fret - cur.Hand) - (prev.Fret - prev.Hand));
                    double c = prevCost[k] + handShift + stringMove + fingerMove + PosCost(cur);
                    if (c < best) { best = c; bi = k; }
                }
                cost[j] = best;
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
            notes[i].Name = MusicNames.NoteName(notes[i].Midi);
        }
    }
}
