namespace GuitarTrainer.Core.Analysis;

/// <summary>ビート同期クロマ + maj/min 24 テンプレート + Viterbi 平滑化でコード進行を推定。</summary>
public static class ChordEstimator
{
    static readonly (string Quality, int[] Intervals)[] Qualities =
        [("maj", [0, 4, 7]), ("min", [0, 3, 7])];

    /// <summary>N(無和音)とみなす類似度。どのコードにもこれ以上似ていなければ N。</summary>
    const double NoChordSim = 0.45;
    const double BassWeight = 0.25;
    const double DiatonicBonus = 0.08;   // 調が分かっているとき、その調の和音を少し優先(長短の取り違え防止)

    /// <summary>その調の音階だけでできる三和音か。短調は V(メジャー)も認める。</summary>
    static bool IsDiatonic(MusicKey key, int root, bool minor)
    {
        int d = MusicKey.Mod12(root - key.Tonic - (key.Minor ? 3 : 0));
        return minor ? d is 2 or 4 or 9 : d is 0 or 5 or 7 || (key.Minor && d == 4);
    }


    /// <summary>24 コードのテンプレート。行ごとに L2 正規化。</summary>
    static double[][] Templates()
    {
        var rows = new List<double[]>();
        foreach (var root in Enumerable.Range(0, 12))
        {
            foreach (var (_, intervals) in Qualities)
            {
                var v = new double[12];
                double[] w = [1.0, 0.9, 0.9];
                for (int k = 0; k < 3; k++) v[(root + intervals[k]) % 12] = w[k];
                rows.Add(v);
            }
        }
        foreach (var r in rows)
        {
            double n = Math.Sqrt(r.Sum(x => x * x));
            for (int i = 0; i < 12; i++) r[i] /= n;
        }
        return rows.ToArray();
    }

    /// <summary>自己遷移を優遇する単純 Viterbi。emissionLog: [T][S]</summary>
    static int[] Viterbi(double[][] emissionLog, double stay)
    {
        int T = emissionLog.Length, S = emissionLog[0].Length;
        double logStay = Math.Log(stay);
        double logSwitch = Math.Log((1 - stay) / (S - 1));
        var dp = (double[])emissionLog[0].Clone();
        var back = new int[T][];

        for (int t = 1; t < T; t++)
        {
            back[t] = new int[S];
            var ndp = new double[S];
            int argmax = 0;
            for (int s = 1; s < S; s++) if (dp[s] > dp[argmax]) argmax = s;
            for (int s = 0; s < S; s++)
            {
                // 遷移は「同じ状態に留まる」か「最良状態から乗り換える」かの二択で足りる
                double staySc = dp[s] + logStay;
                double swSc = dp[argmax] + logSwitch;
                if (argmax == s)
                {
                    swSc = double.MinValue;
                    for (int p = 0; p < S; p++)
                        if (p != s && dp[p] + logSwitch > swSc) { swSc = dp[p] + logSwitch; back[t][s] = p; }
                    if (staySc >= swSc) { back[t][s] = s; ndp[s] = staySc; }
                    else ndp[s] = swSc;
                }
                else if (staySc >= swSc) { back[t][s] = s; ndp[s] = staySc; }
                else { back[t][s] = argmax; ndp[s] = swSc; }
                ndp[s] += emissionLog[t][s];
            }
            dp = ndp;
        }

        var path = new int[T];
        int cur = 0;
        for (int s = 1; s < S; s++) if (dp[s] > dp[cur]) cur = s;
        for (int t = T - 1; t >= 0; t--)
        {
            path[t] = cur;
            if (t > 0) cur = back[t][cur];
        }
        return path;
    }

    public static List<ChordSegment> Estimate(
        FrameFeatures feats, double[] beatTimes, double duration, Func<double, double> rmsDbAt,
        IReadOnlyList<KeySegment>? keys = null)
    {
        int T = feats.Chroma.Length;
        double frameDur = feats.FrameDur;

        // 拍区間ごとにクロマの中央値(拍が取れない曲は 0.5 秒刻み)
        var bounds = new List<double> { 0.0 };
        bounds.AddRange(beatTimes.Where(t => t > 0 && t < duration));
        bounds.Add(duration);
        if (bounds.Count < 4)
        {
            bounds.Clear();
            for (double t = 0; t < duration; t += 0.5) bounds.Add(t);
            bounds.Add(duration);
        }

        var segChroma = new List<double[]>();
        var segBass = new List<double[]>();
        var segSpan = new List<(double A, double B)>();
        for (int i = 0; i + 1 < bounds.Count; i++)
        {
            double a = bounds[i], b = bounds[i + 1];
            int fa = Math.Clamp((int)Math.Ceiling(a / frameDur), 0, T);
            int fb = Math.Clamp((int)Math.Ceiling(b / frameDur), 0, T);
            if (fb <= fa) continue;
            var med = new double[12];
            var tmp = new double[fb - fa];
            for (int pc = 0; pc < 12; pc++)
            {
                for (int t = fa; t < fb; t++) tmp[t - fa] = feats.Chroma[t][pc];
                Array.Sort(tmp);
                med[pc] = tmp.Length % 2 == 1 ? tmp[tmp.Length / 2]
                                              : 0.5 * (tmp[tmp.Length / 2 - 1] + tmp[tmp.Length / 2]);
            }
            // 音の厚い曲では 12 音すべてに底上げが乗り、どのコードにも似なくなる。
            // 平均ぶんを引いて「目立っている音」だけで比べる。
            double mean = med.Average();
            for (int pc = 0; pc < 12; pc++) med[pc] = Math.Max(0, med[pc] - 0.9 * mean);
            double norm = Math.Sqrt(med.Sum(x => x * x)) + 1e-9;
            for (int pc = 0; pc < 12; pc++) med[pc] /= norm;
            segChroma.Add(med);
            var low = new double[12];
            for (int t = fa; t < fb; t++)
                for (int pc = 0; pc < 12; pc++) low[pc] += feats.Bass[t][pc];
            double lowMax = low.Max() + 1e-9;
            for (int pc = 0; pc < 12; pc++) low[pc] /= lowMax;
            segBass.Add(low);
            segSpan.Add((a, b));
        }
        if (segChroma.Count == 0) return [];

        MusicKey? KeyAt(double time)
        {
            if (keys == null || keys.Count == 0) return null;
            foreach (var k in keys) if (time < k.End) return k.Key;
            return keys[^1].Key;
        }

        var templates = Templates();
        int S = templates.Length + 1;   // 最後が N
        var emission = new double[segChroma.Count][];
        for (int t = 0; t < segChroma.Count; t++)
        {
            emission[t] = new double[S];
            bool quiet = rmsDbAt((segSpan[t].A + segSpan[t].B) / 2) < -45;
            for (int s = 0; s < S; s++)
            {
                double sim = s == 24 ? NoChordSim : 0;
                for (int pc = 0; s < 24 && pc < 12; pc++) sim += segChroma[t][pc] * templates[s][pc];
                if (s < 24) sim += BassWeight * (segBass[t][s / 2] - 0.5);   // ベースがルートを弾いているか
                if (s < 24 && KeyAt(segSpan[t].A) is { } key && IsDiatonic(key, s / 2, s % 2 == 1)) sim += DiatonicBonus;
                if (quiet) sim = s == 24 ? 1.0 : sim * 0.3;
                // 鋭さ(^6)と stay=0.8 の組み合わせ。
                emission[t][s] = 6 * Math.Log(Math.Max(sim, 1e-4));
            }
        }
        var path = Viterbi(emission, stay: 0.80);

        // 同一コードの連続をまとめて区間化(N は出力しない)
        var raw = new List<(int State, double Start, double End)>();
        for (int t = 0; t < path.Length; t++)
        {
            if (raw.Count > 0 && raw[^1].State == path[t])
                raw[^1] = (path[t], raw[^1].Start, segSpan[t].B);
            else
                raw.Add((path[t], segSpan[t].A, segSpan[t].B));
        }

        var result = new List<ChordSegment>();
        foreach (var (s, start, end) in raw)
        {
            if (s == 24) continue;
            // 一瞬だけのコードはノイズなので前の区間に吸収
            if (result.Count > 0 && end - start < 0.25 && result[^1].End >= start - 0.01)
            {
                result[^1].End = end;
                continue;
            }
            int root = s / 2;
            string quality = Qualities[s % 2].Quality;
            result.Add(new ChordSegment
            {
                Start = Math.Round(start, 3),
                End = Math.Round(end, 3),
                Label = ChordShapes.LabelFor(root, quality),
                Root = root,
                Quality = quality,
                Frets = ChordShapes.ShapeFor(root, quality),
            });
        }
        return result;
    }
}
