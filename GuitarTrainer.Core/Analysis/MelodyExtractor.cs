namespace GuitarTrainer.Core.Analysis;

/// <summary>何を TAB に起こすか。音域と「高い声部を優先するか」が変わる。</summary>
public enum TranscribeTarget
{
    /// <summary>曲の主旋律(歌・リード)。伴奏より高い声部を優先する。</summary>
    Melody,
    /// <summary>ギター単体に近い音源の単音フレーズ。6弦開放(E2)から全音域。</summary>
    Guitar,
}

/// <summary>
/// 半音サリエンスを Viterbi で追跡し、アタックで区切ってノート列にする。
///   1. 状態 = 各半音 + 無音。跳躍ほど高コスト、ただしアタックの瞬間は跳びやすい
///   2. 音高の変わり目と、同じ音の「弾き直し」(アタック+その音の倍音が増える)で区切る
///   3. 開始時刻は近くのアタックに吸着させる(解析窓の幅だけ滲むのを戻す)
/// </summary>
public static class MelodyExtractor
{
    // しきい値は CLI の bench(12 キー×音域)で調整し、別のランダムフレーズで検証したもの
    const double Sharp = 3.5;          // サリエンス比の効き(大きいほど各フレームの最大値に従う)
    const double JumpBase = 2.6;       // 音が変わること自体のコスト
    const double JumpW = 0.7;          // 跳躍コスト/半音(14 半音で頭打ち)
    const double AttackEase = 0.13;    // アタックの瞬間は音が変わりやすい
    const double VuSwitch = 0.4;       // 有音/無音の切替
    const double Silence = 2.0;        // 鳴っているのに無音とみなすコスト
    const double FloorRatio = 0.40;    // 無音とみなす、曲の大きな音に対する比(圧縮振幅)
    const double HighBonus = 0.025;    // Melody: 高い声部を優先
    const double LowBonus = 0.040;     // Guitar: 倍音より基音を優先
    const double Attack = 1.6;         // 明確なアタックとみなす強さ
    const double RiseGuitar = 0.75;    // 弾き直しとみなす倍音の変化。単体音源はアタックだけでほぼ確定
    const double RiseMelody = 1.15;    // 伴奏つきはドラムと区別するため、増加を要求
    const int RingDrop = 5;            // アタック無しでこれ以上下がったら伴奏の余韻
    const double OutOfRegister = 0.25; // Melody: 今の音域から外れた音のコスト/半音
    const int RegisterWidth = 7;       // 音域の中心からこの半音数までは自由
    const double MinNote = 0.07;       // 秒

    public static (int Low, int High) Range(TranscribeTarget t) =>
        t == TranscribeTarget.Guitar ? (MusicNames.GuitarLow, 86) : (45, 88);

    public static List<NoteEvent> Extract(SalienceMap map, TranscribeTarget target)
    {
        int T = map.Value.Length, N = map.Notes;
        if (T == 0 || N == 0) return [];
        double registerBias = target == TranscribeTarget.Melody ? HighBonus : -LowBonus;

        var frameMax = map.Value.Select(v => v.Max()).ToArray();
        var sorted = frameMax.Where(x => x > 0).OrderBy(x => x).ToArray();
        if (sorted.Length == 0) return [];
        double floor = FloorRatio * sorted[(int)(0.95 * (sorted.Length - 1))];

        var path = Track(map, frameMax, floor, registerBias, null);
        if (target == TranscribeTarget.Melody)
        {
            // 歌やリードは数秒の間ほぼ同じ音域に留まる。1 周目で音域をつかみ、
            // そこから大きく外れた音(歌の切れ目の伴奏やベース)を選びにくくして追い直す。
            path = Track(map, frameMax, floor, registerBias, LocalRegister(path, map));
        }

        // ---- 区切り: 音高の変化 or 弾き直し
        double fd = map.FrameDur;
        var raw = new List<(int State, int A, int B)>();   // [A, B)
        int start = 0;
        for (int t = 1; t <= T; t++)
        {
            bool change = t == T || path[t] != path[start];
            bool again = !change && path[t] < N && t - start >= 4 && IsReattack(map, t, path[t], target == TranscribeTarget.Guitar ? RiseGuitar : RiseMelody);
            if (!change && !again) continue;
            if (path[start] < N) raw.Add((path[start], start, t));
            start = t;
        }

        // ---- 開始をアタックへ吸着(前 90ms / 後 90ms)。直前の音の終わりも合わせる
        int reach = (int)Math.Round(0.09 / fd);
        var notes = new List<(int Midi, double Start, double End)>();
        foreach (var (state, a, b) in raw)
        {
            int peak = -1;
            for (int k = Math.Max(0, a - reach); k <= Math.Min(T - 1, Math.Min(b - 1, a + reach)); k++)
                if (map.Onset[k] > Attack && (peak < 0 || map.Onset[k] > map.Onset[peak])) peak = k;
            double s = (peak >= 0 ? peak : a) * fd, e = b * fd;
            // アタック無しで大きく下がるのは、メロディーが減衰して伴奏の余韻が残っただけ
            if (target == TranscribeTarget.Melody && peak < 0 && notes.Count > 0 &&
                s - notes[^1].End < 0.06 && notes[^1].Midi - (map.Low + state) >= RingDrop) continue;
            if (notes.Count > 0 && notes[^1].End > s) notes[^1] = notes[^1] with { End = s };
            notes.Add((map.Low + state, s, e));
        }

        // 短すぎる音はアタックの滲み。同じ開始時刻に重なったものもここで消える
        var result = new List<NoteEvent>();
        foreach (var (m0, a, b) in notes.Where(n => n.End - n.Start >= MinNote))
        {
            int m = m0;
            while (m < MusicNames.GuitarLow) m += 12;
            while (m > MusicNames.GuitarHigh) m -= 12;
            if (result.Count > 0 && result[^1].Midi == m && a - (result[^1].T + result[^1].D) < 0.04 &&
                !NearOnset(map, a))
            {
                result[^1].D = Math.Round(b - result[^1].T, 3);   // アタック無しの分断は 1 音に戻す
                continue;
            }
            result.Add(new NoteEvent { T = Math.Round(a, 3), D = Math.Round(b - a, 3), Midi = m });
        }
        return result;
    }

    /// <summary>Viterbi 追跡。戻り値はフレームごとの半音 index(無音は map.Notes)。</summary>
    static int[] Track(SalienceMap map, double[] frameMax, double floor, double registerBias, double[]? register)
    {
        int T = map.Value.Length, N = map.Notes;
        var cost = new double[N + 1];
        var next = new double[N + 1];
        var back = new int[T][];
        for (int t = 0; t < T; t++)
        {
            back[t] = new int[N + 1];
            double ease = map.Onset[t] > Attack || (t + 1 < T && map.Onset[t + 1] > Attack) ? AttackEase : 1.0;
            for (int j = 0; j <= N; j++)
            {
                double emit = j == N
                    ? (frameMax[t] < floor ? 0.3 : -Silence)
                    : Sharp * Math.Log(Math.Max(map.Value[t][j], 1e-6) / Math.Max(frameMax[t], floor))
                      + registerBias * j
                      - (register == null ? 0 : OutOfRegister * Math.Max(0, Math.Abs(j - register[t]) - RegisterWidth));
                if (t == 0) { next[j] = emit; continue; }
                double best = cost[j];
                int bi = j;
                for (int i = 0; i <= N; i++)
                {
                    if (i == j) continue;
                    double c = cost[i] - (i == N || j == N
                        ? VuSwitch
                        : (JumpBase + JumpW * Math.Min(Math.Abs(i - j), 14)) * ease);
                    if (c > best) { best = c; bi = i; }
                }
                next[j] = best + emit;
                back[t][j] = bi;
            }
            (cost, next) = (next, cost);
        }
        var path = new int[T];
        int cur = Array.IndexOf(cost, cost.Max());
        for (int t = T - 1; t >= 0; t--)
        {
            path[t] = cur;
            cur = back[t][cur];
        }
        return path;
    }

    /// <summary>前後 6 秒の有音フレームの中央値(=今の音域の中心)。</summary>
    static double[] LocalRegister(int[] path, SalienceMap map)
    {
        int half = (int)(6 / map.FrameDur), T = path.Length, silent = map.Notes;
        // アタック直後はメロディーが最も目立ち、減衰すると伴奏が残る。直後の 0.1 秒を重く数える
        var weight = new int[T];
        for (int t = 0, since = 99; t < T; t++)
        {
            since = map.Onset[t] > Attack ? 0 : since + 1;
            weight[t] = since <= 4 ? 4 : 1;
        }
        var count = new int[silent + 1];
        int voiced = 0;
        void Move(int t, int d) { if (path[t] < silent) { count[path[t]] += d * weight[t]; voiced += d * weight[t]; } }
        for (int t = 0; t < Math.Min(T, half); t++) Move(t, 1);
        var r = new double[T];
        double last = silent / 2.0;
        for (int t = 0; t < T; t++)
        {
            if (t + half < T) Move(t + half, 1);
            if (t - half - 1 >= 0) Move(t - half - 1, -1);
            // 高い側に寄せた分位点。伴奏の混入は主に下側へ外れるため
            int need = (int)(0.65 * voiced), acc = 0;
            for (int j = 0; voiced > 0 && j < silent; j++)
                if ((acc += count[j]) > need) { last = j; break; }
            r[t] = last;
        }
        return r;
    }

    static bool NearOnset(SalienceMap map, double time)
    {
        int c = (int)Math.Round(time / map.FrameDur);
        for (int k = Math.Max(0, c - 1); k <= Math.Min(map.Onset.Length - 1, c + 1); k++)
            if (map.Onset[k] > Attack) return true;
        return false;
    }

    /// <summary>アタックがあり、かつ「その音の」倍音が増えたか。ドラムだけのアタックでは増えない。</summary>
    static bool IsReattack(SalienceMap map, int t, int state, double rise)
    {
        var o = map.Onset;
        if (o[t] < Attack || (t > 0 && o[t - 1] > o[t]) || (t + 1 < o.Length && o[t + 1] > o[t])) return false;
        double before = map.Partial[Math.Max(0, t - 4)][state];
        double after = 0;
        for (int k = t; k <= Math.Min(o.Length - 1, t + 4); k++) after = Math.Max(after, map.Partial[k][state]);
        return after > rise * before;
    }
}
