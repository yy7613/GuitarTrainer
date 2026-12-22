using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.Core.Game;

/// <summary>1 回の演奏の振り返り。どこを直せばよいかを文章と「苦手区間」で返す。</summary>
public sealed class PracticeReport
{
    public List<string> Tips { get; } = [];
    /// <summary>もっともミスの多い区間(A-B ループ用)。ミスが少なければ null。</summary>
    public (double Start, double End)? WeakSpan { get; private set; }

    public static PracticeReport Create(GameSession s, bool chordMode)
    {
        var r = new PracticeReport();
        if (chordMode) r.Chords(s);
        else r.Melody(s);
        return r;
    }

    void Melody(GameSession s)
    {
        var notes = s.Analysis.Notes;
        var judged = Enumerable.Range(0, notes.Count).Where(i => s.NoteStates[i] != NoteStatus.Pending).ToList();
        var hits = judged.Where(i => s.NoteStates[i] == NoteStatus.Hit).ToList();
        var misses = judged.Where(i => s.NoteStates[i] == NoteStatus.Miss).ToList();
        if (judged.Count == 0) return;

        if (hits.Count >= 5)
        {
            double ms = hits.Select(i => s.TimingError[i]).Order().ElementAt(hits.Count / 2) * 1000;
            if (Math.Abs(ms) >= 40)
                Tips.Add($"全体に {Math.Abs(ms):F0}ms {(ms > 0 ? "遅れ" : "早め")}気味(毎回同じなら「判定補正」で調整)");
        }

        var bends = hits.Where(i => notes[i].Technique == Technique.Bend && s.Tech[i].Done).ToList();
        int flat = bends.Count(i => s.Tech[i].Rise < notes[i].Bend - 0.4), sharp = bends.Count(i => s.Tech[i].Rise > notes[i].Bend + 0.4);
        if (flat > 0) Tips.Add($"チョーキングの上げ足りない音が {flat}/{bends.Count}(平均 {bends.Average(i => s.Tech[i].Rise):F1} 半音)。薬指に中指・人差し指も添えて押し上げる");
        if (sharp > 0) Tips.Add($"チョーキングの上げすぎが {sharp}/{bends.Count}。目標のフレットの音を先に弾いて耳で覚える");
        var vib = hits.Where(i => notes[i].Technique == Technique.Vibrato && s.Tech[i].Done).ToList();
        int still = vib.Count(i => !s.Tech[i].Ok);
        if (still > 0) Tips.Add($"ビブラートの揺れが検出できない音が {still}/{vib.Count}。ゆっくり大きく、同じ幅で揺らす");
        int picked = hits.Count(i => s.Tech[i].Picked), legato = hits.Count(i => notes[i].IsLegato);
        if (legato >= 4 && picked * 2 > legato) Tips.Add($"ピッキングせずに鳴らす音のうち {picked}/{legato} 回が強く立ち上がっている(弾き直していないか確認)");

        // ミスの多い弦・フレット。3 回以上出てきて半分以上外した場所だけ
        foreach (var g in judged.Where(i => !notes[i].TimingOnly).GroupBy(i => (notes[i].StringIndex, notes[i].Fret))
                     .Select(g => (g.Key, Total: g.Count(), Miss: g.Count(i => s.NoteStates[i] == NoteStatus.Miss)))
                     .Where(g => g.Total >= 3 && g.Miss * 2 >= g.Total)
                     .OrderByDescending(g => g.Miss).Take(2))
            Tips.Add($"{6 - g.Key.StringIndex}弦{g.Key.Fret}f を {g.Total} 回中 {g.Miss} 回ミス");

        // ポジション移動の直後に崩れていないか
        var after = judged.Where(i => i > 0 && notes[i].Hand != notes[i - 1].Hand).ToList();
        if (after.Count >= 3 && misses.Count > 0)
        {
            double shiftMiss = after.Count(i => s.NoteStates[i] == NoteStatus.Miss) / (double)after.Count;
            if (shiftMiss >= 0.4 && shiftMiss > 1.3 * misses.Count / judged.Count)
                Tips.Add($"ポジション移動の直後のミスが多い({shiftMiss:P0})。移動だけを取り出して練習");
        }

        // 何の音を弾いていたか
        var wrong = misses.Where(i => s.PlayedMidi[i] > 0).ToList();
        int semitone = wrong.Count(i => MusicKey.Mod12(s.PlayedMidi[i] - notes[i].Midi) is 1 or 11);
        if (semitone >= 3) Tips.Add($"1 フレット隣を押さえたミスが {semitone} 回");
        int octave = judged.Count(s.IsOctaveOff);
        if (octave >= 3) Tips.Add($"オクターブ違いが {octave} 回(ポジション表示を確認)");
        int silent = misses.Count - wrong.Count;
        if (misses.Count >= 4 && silent * 2 > misses.Count)
            Tips.Add($"ミスの {100 * silent / misses.Count}% は音が検出されていない(弾き遅れ・音量不足)");

        SetWeak(misses.Select(i => notes[i].T).ToList(), judged.Count, s.Analysis);
    }

    void Chords(GameSession s)
    {
        var chords = s.Analysis.Chords;
        var done = Enumerable.Range(0, chords.Count).Where(i => s.ChordStats[i].Done).ToList();
        var misses = done.Where(i => !s.ChordStats[i].Hit).ToList();
        foreach (var g in done.GroupBy(i => chords[i].Label)
                     .Select(g => (g.Key, Total: g.Count(), Miss: g.Count(i => !s.ChordStats[i].Hit)))
                     .Where(g => g.Total >= 2 && g.Miss * 2 >= g.Total)
                     .OrderByDescending(g => g.Miss).Take(2))
            Tips.Add($"{g.Key} を {g.Total} 回中 {g.Miss} 回ミス");
        foreach (var g in misses.Where(i => i > 0 && chords[i - 1].Label != chords[i].Label)
                     .GroupBy(i => $"{chords[i - 1].Label} → {chords[i].Label}")
                     .Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).Take(1))
            Tips.Add($"{g.Key} の切り替えでつまずきやすい");
        SetWeak(misses.Select(i => chords[i].Start).ToList(), done.Count, s.Analysis);
    }

    /// <summary>2 小節ぶんの窓で最もミスが集まる所。前に 1 拍の助走をつける。</summary>
    void SetWeak(List<double> missTimes, int judged, AnalysisResult a)
    {
        if (missTimes.Count < 3 || missTimes.Count * 10 < judged) return;
        double beat = a.Tempo > 40 ? 60 / a.Tempo : 0.5, span = 8 * beat;
        double best = missTimes.MaxBy(t => missTimes.Count(x => x >= t && x < t + span));
        if (missTimes.Count(x => x >= best && x < best + span) < 2) return;
        WeakSpan = (Math.Max(0, best - beat), Math.Min(a.Duration, best + span));
    }
}
