namespace GuitarTrainer.Core.Analysis;

/// <summary>
/// 倍音サリエンスの候補ピークを Viterbi で平滑追跡してメロディーを抽出する
/// （簡易 Melodia。混合音源から主旋律を追跡する）。
/// </summary>
public static class MelodyExtractor
{
    const double JumpW = 0.15;      // 音程ジャンプのコスト/半音(14半音でキャップ)
    const double VuSwitch = 1.8;    // 有声/無声の切替コスト

    public static List<NoteEvent> Extract(FrameFeatures feats)
    {
        int T = feats.Cands.Length;
        if (T == 0) return [];
        double frameDur = feats.FrameDur;

        // 無声判定のグローバル閾値: 有音フレーム最大値の 95 パーセンタイル × 0.10
        var positive = feats.FrameMax.Where(x => x > 0).ToArray();
        double globalThr = 0;
        if (positive.Length > 0)
        {
            Array.Sort(positive);
            globalThr = 0.10 * positive[(int)(0.95 * (positive.Length - 1))];
        }

        // 状態: [0] = 無声(NaN)、[1..] = 候補ピッチ
        var stateMidi = new double[T][];
        var emis = new double[T][];
        for (int t = 0; t < T; t++)
        {
            var cands = feats.Cands[t];
            double fm = feats.FrameMax[t];
            stateMidi[t] = new double[cands.Length + 1];
            emis[t] = new double[cands.Length + 1];
            stateMidi[t][0] = double.NaN;
            emis[t][0] = fm < globalThr ? Math.Log(0.5) : Math.Log(0.05);
            for (int j = 0; j < cands.Length; j++)
            {
                stateMidi[t][j + 1] = cands[j].Midi;
                // 高い声部をわずかに優遇(メロディーは最上声のことが多い)
                emis[t][j + 1] = Math.Log(cands[j].Sal / fm + 1e-9) + 0.02 * cands[j].Midi;
            }
        }

        static double Trans(double m1, double m2)
        {
            bool u1 = double.IsNaN(m1), u2 = double.IsNaN(m2);
            if (u1 && u2) return 0.0;
            if (u1 || u2) return -VuSwitch;
            return -JumpW * Math.Min(Math.Abs(m1 - m2), 14.0);
        }

        var cost = (double[])emis[0].Clone();
        var backs = new int[T][];
        for (int t = 1; t < T; t++)
        {
            int nPrev = stateMidi[t - 1].Length, nCur = stateMidi[t].Length;
            var ncost = new double[nCur];
            backs[t] = new int[nCur];
            for (int j = 0; j < nCur; j++)
            {
                double best = double.MinValue;
                int bi = 0;
                for (int i = 0; i < nPrev; i++)
                {
                    double c = cost[i] + Trans(stateMidi[t - 1][i], stateMidi[t][j]);
                    if (c > best) { best = c; bi = i; }
                }
                ncost[j] = best + emis[t][j];
                backs[t][j] = bi;
            }
            cost = ncost;
        }

        var midiTrack = new double[T];
        int cur = 0;
        for (int j = 1; j < cost.Length; j++) if (cost[j] > cost[cur]) cur = j;
        for (int t = T - 1; t >= 0; t--)
        {
            midiTrack[t] = stateMidi[t][cur];
            if (t > 0) cur = backs[t][cur];
        }

        // 丸め → NaN 保持の中央値フィルタ(幅5)
        for (int t = 0; t < T; t++)
            if (!double.IsNaN(midiTrack[t])) midiTrack[t] = Math.Round(midiTrack[t]);
        midiTrack = MedianFilterNan(midiTrack, 5);

        // 連続同音ラン → ノート化
        var rawNotes = new List<(int Midi, double Start, double End)>();
        (int Midi, double Start, double End)? run = null;
        for (int t = 0; t < T; t++)
        {
            double tm = t * frameDur;
            if (double.IsNaN(midiTrack[t]))
            {
                if (run != null) { rawNotes.Add(run.Value); run = null; }
                continue;
            }
            int m = (int)midiTrack[t];
            if (run != null && run.Value.Midi == m)
                run = (m, run.Value.Start, tm + frameDur);
            else
            {
                if (run != null) rawNotes.Add(run.Value);
                run = (m, tm, tm + frameDur);
            }
        }
        if (run != null) rawNotes.Add(run.Value);

        // 短すぎるノートを捨て、同音の微小ギャップを結合
        var merged = new List<(int Midi, double Start, double End)>();
        foreach (var n in rawNotes.Where(n => n.End - n.Start >= 0.09))
        {
            if (merged.Count > 0 && merged[^1].Midi == n.Midi && n.Start - merged[^1].End < 0.06)
                merged[^1] = (n.Midi, merged[^1].Start, n.End);
            else
                merged.Add(n);
        }

        // ギター音域へオクターブ移調で収める
        var result = new List<NoteEvent>();
        foreach (var (m0, a, b) in merged)
        {
            int m = m0;
            while (m < MusicNames.GuitarLow) m += 12;
            while (m > MusicNames.GuitarHigh) m -= 12;
            result.Add(new NoteEvent
            {
                T = Math.Round(a, 3),
                D = Math.Round(b - a, 3),
                Midi = m,
            });
        }
        return result;
    }

    static double[] MedianFilterNan(double[] a, int width)
    {
        var outp = (double[])a.Clone();
        int half = width / 2;
        var buf = new List<double>(width);
        for (int i = 0; i < a.Length; i++)
        {
            if (double.IsNaN(a[i])) continue;
            buf.Clear();
            for (int k = Math.Max(0, i - half); k <= Math.Min(a.Length - 1, i + half); k++)
                if (!double.IsNaN(a[k])) buf.Add(a[k]);
            if (buf.Count > 0)
            {
                buf.Sort();
                outp[i] = buf.Count % 2 == 1 ? buf[buf.Count / 2]
                                             : 0.5 * (buf[buf.Count / 2 - 1] + buf[buf.Count / 2]);
            }
        }
        return outp;
    }
}
