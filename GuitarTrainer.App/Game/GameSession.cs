using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;

namespace GuitarTrainer.App.Game;

public enum NoteStatus { Pending, Hit, Miss }
public enum NoteGrade { None, Good, Perfect }

/// <summary>
/// 採点セッション。メロディーはリズムゲーム式:
/// 「ノート開始時刻±判定窓の中にアタック(オンセット)があり、
///   その瞬間の音程(音名)が一致」したときだけ HIT。
/// タイミング精度で PERFECT / GOOD の2段階。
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

    public double TimingWindow => _timingWin;

    public GameSession(AnalysisResult analysis, Difficulty difficulty = Difficulty.Normal)
    {
        Analysis = analysis;
        Difficulty = difficulty;
        (_pitchTol, _confirmNeed, _timingWin, _chordRatio, _scoreMult) = difficulty switch
        {
            Difficulty.Easy => (0.8, 2, 0.30, 0.20, 0.8),
            Difficulty.Hard => (0.35, 3, 0.15, 0.45, 1.5),
            _ => (0.6, 2, 0.22, 0.30, 1.0),
        };
        NoteStates = new NoteStatus[analysis.Notes.Count];
        Grades = new NoteGrade[analysis.Notes.Count];
        JudgedAt = new double[analysis.Notes.Count];
        Array.Fill(JudgedAt, -10);
        ChordStats = new ChordStat[analysis.Chords.Count];
    }

    public NoteStatus[] NoteStates { get; }
    public NoteGrade[] Grades { get; }
    public double[] JudgedAt { get; }       // 判定した曲時間(表示フェード用)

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
    public void JudgeMelody(double jt, double? detMidi, double? newOnsetT)
    {
        var notes = Analysis.Notes;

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
            if (d > _timingWin) continue;
            if (PcDist(dm, n.Midi) >= _pitchTol) continue;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        if (best < 0)
        {
            _onsetConfirm = 0;   // 音程不一致(まだ立ち上がりかもしれないので猶予内は再試行)
            return;
        }
        if (++_onsetConfirm < _confirmNeed) return;

        bool perfect = bestDist <= _timingWin * 0.5;
        NoteStates[best] = NoteStatus.Hit;
        Grades[best] = perfect ? NoteGrade.Perfect : NoteGrade.Good;
        JudgedAt[best] = jt;
        Hits++;
        if (perfect) Perfects++;
        Combo++;
        MaxCombo = Math.Max(MaxCombo, Combo);
        Score += (int)Math.Round((perfect ? 150 : 100) * ComboMult * _scoreMult);
        _onsetT = null;   // 1アタックにつき1ノート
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
                    var tpl = LiveChroma.Template(c.Root, c.Quality);
                    if (LiveChroma.CosSim(chroma, tpl) > 0.5) st.Matched++;
                }
                break;
            }
        }
    }
}
