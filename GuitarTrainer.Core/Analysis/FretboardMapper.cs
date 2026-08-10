namespace GuitarTrainer.Core.Analysis;

/// <summary>運指 DP: 移動距離+ハイポジション回避を最小化して弦・フレットを決める。</summary>
public static class FretboardMapper
{
    public static void Assign(List<NoteEvent> notes)
    {
        if (notes.Count == 0) return;
        var open = MusicNames.OpenStrings;

        var cands = new List<(int S, int F)>[notes.Count];
        for (int i = 0; i < notes.Count; i++)
        {
            cands[i] = [];
            for (int s = 0; s < 6; s++)
            {
                int f = notes[i].Midi - open[s];
                if (f >= 0 && f <= MusicNames.MaxFret) cands[i].Add((s, f));
            }
            if (cands[i].Count == 0)  // 音域クランプ済みなので来ないはずだが保険
                cands[i].Add((5, Math.Clamp(notes[i].Midi - open[5], 0, MusicNames.MaxFret)));
        }

        static double PosCost(int f) => 0.15 * f + (f > 12 ? 3.0 : 0.0);

        var prevCost = cands[0].Select(c => PosCost(c.F)).ToArray();
        var backs = new int[notes.Count][];
        backs[0] = new int[cands[0].Count];

        for (int i = 1; i < notes.Count; i++)
        {
            var cost = new double[cands[i].Count];
            var back = new int[cands[i].Count];
            for (int j = 0; j < cands[i].Count; j++)
            {
                var (s, f) = cands[i][j];
                double best = double.MaxValue;
                int bi = 0;
                for (int k = 0; k < cands[i - 1].Count; k++)
                {
                    var (ps, pf) = cands[i - 1][k];
                    double move = (f == 0 || pf == 0) ? 0.0 : Math.Abs(f - pf);
                    double c = prevCost[k] + move + 0.7 * Math.Abs(s - ps) + PosCost(f);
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
            var (s, f) = cands[i][picks[i]];
            notes[i].StringIndex = s;
            notes[i].Fret = f;
            notes[i].Name = MusicNames.NoteName(notes[i].Midi);
        }
    }
}
