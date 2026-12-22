using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;

namespace GuitarTrainer.Core.Game;

public enum NoteStatus { Pending, Hit, Miss }
public enum NoteGrade { None, Good, Perfect }

/// <summary>
/// 採点セッション。メロディーはリズムゲーム式:
/// 「ノート開始時刻±判定窓の中にアタック(オンセット)があり、
///   その瞬間の音程(音名)が一致」したときだけ HIT。
/// タイミング精度で PERFECT / GOOD の2段階。
/// 音の高さ(オクターブ)は難易度で扱いを変える: 優しい=不問、普通=違えば GOOD 止まり、難しい=不一致扱い。
/// MISS には「何の音が鳴っていたか」を残し、練習後の振り返り(PracticeReport)に使う。
/// </summary>
public sealed class GameSession
{
    public AnalysisResult Analysis { get; }
    public Difficulty Difficulty { get; }

    // 難易度パラメータ
    readonly double _pitchTol;      // 許容ピッチ差(半音、音名ベース)
    readonly int _confirmNeed;      // オンセット後に必要なピッチ一致フレーム数
    readonly double _timingWin;     // 判定窓 ±秒
    readonly double _chordRatio;    // コード HIT に必要な一致率
    readonly double _scoreMult;     // スコア倍率
    readonly double _chordMargin;   // 他のコードの方が似ていても許す差

    public double TimingWindow => _timingWin;

    public GameSession(AnalysisResult analysis, Difficulty difficulty = Difficulty.Normal)
    {
        Analysis = analysis;
        Difficulty = difficulty;
        (_pitchTol, _confirmNeed, _timingWin, _chordRatio, _scoreMult, _chordMargin) = difficulty switch
        {
            Difficulty.Easy => (0.8, 2, 0.30, 0.20, 0.8, 0.12),
            Difficulty.Hard => (0.35, 3, 0.15, 0.45, 1.5, 0.0),
            _ => (0.6, 2, 0.22, 0.30, 1.0, 0.05),
        };
        NoteStates = new NoteStatus[analysis.Notes.Count];
        Grades = new NoteGrade[analysis.Notes.Count];
        JudgedAt = new double[analysis.Notes.Count];
        Array.Fill(JudgedAt, -10);
        PlayedMidi = new int[analysis.Notes.Count];
        TimingError = new double[analysis.Notes.Count];
        Tech = new TechResult[analysis.Notes.Count];
        ChordStats = new ChordStat[analysis.Chords.Count];
    }

    public NoteStatus[] NoteStates { get; }
    public NoteGrade[] Grades { get; }
    public double[] JudgedAt { get; }       // 判定した曲時間(表示フェード用)

    /// <summary>そのノートのところで鳴っていた音(0=何も鳴っていない)。</summary>
    public int[] PlayedMidi { get; }
    /// <summary>HIT したノートのタイミング(正=遅い、秒)。</summary>
    public double[] TimingError { get; }

    /// <summary>奏法のできばえ。HIT(タイミングと音)とは別に採点する。</summary>
    public struct TechResult
    {
        /// <summary>鳴らし始めてから上がった最大の半音数(チョーキング)。</summary>
        public double Rise;
        /// <summary>音程の揺れの往復回数(ビブラート)。</summary>
        public int Swings;
        public bool Picked;      // ピッキングせずに鳴らす音を、弾いていた
        public bool Done, Ok;
        internal double Extreme; // 直前の折り返し点
        internal int Dir;
    }
    public TechResult[] Tech { get; }

    /// <summary>音程の動きを追って採点する奏法か。</summary>
    static bool Tracked(NoteEvent n) => n.Technique is Technique.Bend or Technique.Vibrato;

    /// <summary>
    /// レッスンの採点。Accuracy と違い、ループやシークで弾き直しても 1 音は 1 回と数える。
    /// 奏法(チョーキング・ビブラート)の失敗はミスと同じ扱い。Coverage は判定が済んだ割合。
    /// </summary>
    public (double Accuracy, double Coverage) LessonScore(bool chordMode)
    {
        int total, done, ok;
        if (chordMode)
        {
            total = ChordStats.Length;
            done = ChordStats.Count(c => c.Done);
            ok = ChordStats.Count(c => c.Hit);
        }
        else
        {
            total = NoteStates.Length;
            done = NoteStates.Count(n => n != NoteStatus.Pending);
            ok = Enumerable.Range(0, total).Count(i => NoteStates[i] == NoteStatus.Hit && Tech[i] is not { Done: true, Ok: false });
        }
        return (done == 0 ? 0 : (double)ok / done, total == 0 ? 0 : (double)done / total);
    }

    /// <summary>音名は合っているがオクターブが違ったか。</summary>
    public bool IsOctaveOff(int i) =>
        PlayedMidi[i] > 0 && PlayedMidi[i] != Analysis.Notes[i].Midi &&
        (PlayedMidi[i] - Analysis.Notes[i].Midi) % 12 == 0;

    public struct ChordStat { public int Matched, Total; public bool Done, Hit; }
    public ChordStat[] ChordStats { get; }

    public int Score { get; private set; }
    public int Combo { get; private set; }
    public int MaxCombo { get; private set; }
    public int Hits { get; private set; }
    public int Misses { get; private set; }
    public int Perfects { get; private set; }
    public bool ResultShown { get; set; }

    public double Accuracy => Hits + Misses > 0 ? (double)Hits / (Hits + Misses) : 0;

    double ComboMult => 1 + Math.Min(Combo, 20) * 0.05;

    // 未消費オンセット(補正済み曲時間)
    double? _onsetT;
    int _onsetConfirm;
    bool _onsetPicked;

    public void ResetAll() => ResetFrom(-1);

    /// <summary>シーク時: 巻き戻した先より未来の判定をやり直せるように戻す。</summary>
    public void ResetFrom(double t)
    {
        for (int i = 0; i < Analysis.Notes.Count; i++)
        {
            if (Analysis.Notes[i].T + _timingWin >= t)
            {
                NoteStates[i] = NoteStatus.Pending;
                Grades[i] = NoteGrade.None;
                JudgedAt[i] = -10;
                PlayedMidi[i] = 0;
                TimingError[i] = 0;
                Tech[i] = default;
            }
        }
        for (int i = 0; i < Analysis.Chords.Count; i++)
        {
            if (Analysis.Chords[i].End >= t)
                ChordStats[i] = default;
        }
        if (t < 0.5)
        {
            Score = Combo = MaxCombo = Hits = Misses = Perfects = 0;
        }
        _onsetT = null;
        _onsetConfirm = 0;
        ResultShown = false;
    }

    static double PcDist(double a, double b)
    {
        double d = ((a - b) % 12 + 12) % 12;
        return Math.Min(d, 12 - d);
    }

    /// <summary>
    /// メロディー判定。jt = 補正済み曲時刻、detMidi = いまの検出音(なければ null)、
    /// newOnsetT = 新しいアタックの曲時刻(このフレームで発生していなければ null)。
    /// </summary>
    public void JudgeMelody(double jt, double? detMidi, double? newOnsetT,
                            double? newStrumT = null, bool picked = true)
    {
        var notes = Analysis.Notes;
        TrackTechnique(jt, detMidi);
        if (newStrumT is double st) JudgeStrum(jt, st);

        // 判定窓が過ぎたノートは MISS
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.T + _timingWin + 0.15 < jt)
            {
                if (NoteStates[i] == NoteStatus.Pending)
                {
                    NoteStates[i] = NoteStatus.Miss;
                    JudgedAt[i] = jt;
                    Misses++;
                    Combo = 0;
                }
                continue;
            }
            if (n.T - _timingWin > jt) break;   // ノートは時刻順
        }

        if (newOnsetT is double o)
        {
            _onsetT = o;
            _onsetPicked = picked;
            _onsetConfirm = 0;
        }
        if (_onsetT is not double ot) return;
        if (jt - ot > 0.30)   // 音程が確定しないまま猶予切れ
        {
            _onsetT = null;
            return;
        }
        if (detMidi is not double dm) return;

        // オンセット時刻に最も近い pending ノートのうち音名が一致するもの
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.T - ot > _timingWin) break;
            if (NoteStates[i] != NoteStatus.Pending) continue;
            double d = Math.Abs(n.T - ot);
            if (d > _timingWin || n.TimingOnly) continue;
            if (PcDist(dm, n.Midi) >= _pitchTol) continue;
            if (Difficulty == Difficulty.Hard && Math.Abs(dm - n.Midi) > 6) continue;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        if (best < 0)
        {
            _onsetConfirm = 0;   // 音程不一致(まだ立ち上がりかもしれないので猶予内は再試行)
            RememberWrong(ot, dm);
            return;
        }
        if (++_onsetConfirm < _confirmNeed) return;

        PlayedMidi[best] = (int)Math.Round(dm);
        TimingError[best] = ot - notes[best].T;
        bool perfect = bestDist <= _timingWin * 0.5 &&
                       (Difficulty == Difficulty.Easy || !IsOctaveOff(best));
        Hit(best, jt, perfect);
        if (notes[best].IsLegato)
        {
            // 弾き直しても音は合うので HIT のまま。振り返りで伝えるだけにする
            Tech[best].Picked = _onsetPicked;
        }
        _onsetT = null;   // 1アタックにつき1ノート
    }

    void Hit(int i, double jt, bool perfect)
    {
        NoteStates[i] = NoteStatus.Hit;
        Grades[i] = perfect ? NoteGrade.Perfect : NoteGrade.Good;
        JudgedAt[i] = jt;
        Hits++;
        if (perfect) Perfects++;
        Combo++;
        MaxCombo = Math.Max(MaxCombo, Combo);
        Score += (int)Math.Round((perfect ? 150 : 100) * ComboMult * _scoreMult);
    }

    /// <summary>ストローク/ブラッシング: 音の高さは見ず、最も近い 1 回をタイミングだけで判定。</summary>
    void JudgeStrum(double jt, double t)
    {
        int best = -1;
        for (int i = 0; i < Analysis.Notes.Count; i++)
        {
            var n = Analysis.Notes[i];
            if (n.T - t > _timingWin) break;
            if (!n.TimingOnly || NoteStates[i] != NoteStatus.Pending || Math.Abs(n.T - t) > _timingWin) continue;
            if (best < 0 || Math.Abs(n.T - t) < Math.Abs(Analysis.Notes[best].T - t)) best = i;
        }
        if (best < 0) return;
        TimingError[best] = t - Analysis.Notes[best].T;
        Hit(best, jt, Math.Abs(TimingError[best]) <= _timingWin * 0.5);
    }

    /// <summary>チョーキングの上がり幅とビブラートの揺れを、音が鳴っている間ずっと測る。</summary>
    void TrackTechnique(double jt, double? detMidi)
    {
        for (int i = 0; i < Analysis.Notes.Count; i++)
        {
            var n = Analysis.Notes[i];
            if (n.T > jt) break;
            if (!Tracked(n) || NoteStates[i] != NoteStatus.Hit || Tech[i].Done) continue;
            ref var r = ref Tech[i];
            if (jt > n.T + n.D)
            {
                r.Done = true;
                r.Ok = n.Technique == Technique.Bend ? Math.Abs(r.Rise - n.Bend) <= 0.4 : r.Swings >= 3;
                if (r.Ok) Score += (int)Math.Round(50 * _scoreMult);
                continue;
            }
            if (detMidi is not double m) continue;
            double d = ((m - n.Midi) % 12 + 18) % 12 - 6;       // オクターブの揺れを無視した差
            if (d is < -1 or > 3.5) continue;                   // 別の音・検出の乱れ
            r.Rise = Math.Max(r.Rise, d);
            // 0.12 半音以上の折り返しを 1 回と数える
            if (r.Dir == 0) { r.Dir = 1; r.Extreme = d; }
            if ((d - r.Extreme) * r.Dir > 0) r.Extreme = d;
            else if (Math.Abs(d - r.Extreme) >= 0.12) { r.Dir = -r.Dir; r.Extreme = d; r.Swings++; }
        }
    }

    /// <summary>不一致の音を、時刻が最も近い未判定ノートに記録する(判定には影響しない)。</summary>
    void RememberWrong(double onset, double midi)
    {
        int near = -1;
        for (int i = 0; i < Analysis.Notes.Count; i++)
        {
            double d = Math.Abs(Analysis.Notes[i].T - onset);
            if (Analysis.Notes[i].T - onset > _timingWin) break;
            if (NoteStates[i] != NoteStatus.Pending || d > _timingWin || Analysis.Notes[i].TimingOnly) continue;
            if (near < 0 || d < Math.Abs(Analysis.Notes[near].T - onset)) near = i;
        }
        if (near >= 0) PlayedMidi[near] = (int)Math.Round(midi);
    }

    /// <summary>
    /// 鳴っている和音が目標のコードか。構成音が 2 つ重なるコード(C と Am)は類似度だけでは
    /// 区別できないので、「他のどのコードよりも(ほぼ)似ている」ことも要求する。
    /// </summary>
    public static bool ChordMatches(double[] chroma, int root, string quality, double margin)
    {
        double target = LiveChroma.CosSim(chroma, LiveChroma.Template(root, quality));
        if (target <= 0.5) return false;
        // 比較相手は三和音。7th は、その三和音部分に負けても正解とみなす
        string triad = ChordShapes.IsMinor(quality) ? "min" : "maj";
        for (int r = 0; r < 12; r++)
            foreach (var q in (string[])["maj", "min"])
            {
                if (r == root && (q == triad || quality == "5")) continue;
                if (LiveChroma.CosSim(chroma, LiveChroma.Template(r, q)) > target + margin) return false;
            }
        return true;
    }

    /// <summary>コード判定(区間中のクロマ一致率)。</summary>
    public void JudgeChord(double jt, Func<double[]?> chromaProvider, double rms)
    {
        var chords = Analysis.Chords;
        for (int i = 0; i < chords.Count; i++)
        {
            var c = chords[i];
            ref var st = ref ChordStats[i];
            if (st.Done) continue;
            if (c.End < jt)
            {
                st.Done = true;
                st.Hit = st.Total >= 5 && (double)st.Matched / st.Total >= _chordRatio;
                if (st.Hit)
                {
                    Hits++;
                    Combo++;
                    MaxCombo = Math.Max(MaxCombo, Combo);
                    Score += (int)Math.Round(200 * ComboMult * _scoreMult);
                }
                else
                {
                    Misses++;
                    Combo = 0;
                }
                continue;
            }
            if (c.Start <= jt && jt < c.End)
            {
                if (rms > 0.004 && chromaProvider() is double[] chroma)
                {
                    st.Total++;
                    if (ChordMatches(chroma, c.Root, c.Quality, _chordMargin)) st.Matched++;
                }
                break;
            }
        }
    }
}
