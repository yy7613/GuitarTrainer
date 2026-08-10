namespace GuitarTrainer.Core.Analysis;

public enum Difficulty { Easy, Normal, Hard }

/// <summary>
/// 難易度に応じて譜面の密度を変える。
///   優しい: メロディーは1拍1音まで(拍ごとに最長ノート)・短音カット、コードは2拍未満を吸収
///   普通:   解析結果そのまま
///   難しい: データは同じだが判定が厳しくなる(GameSession 側)+スコア1.5倍
/// </summary>
public static class DifficultyFilter
{
    public static AnalysisResult Apply(AnalysisResult a, Difficulty d)
    {
        if (d != Difficulty.Easy) return a;

        double beat = a.Tempo > 40 ? 60.0 / a.Tempo : 0.5;

        // メロディー: 拍バケットごとに最長ノートを1つだけ残す
        var buckets = new Dictionary<long, NoteEvent>();
        foreach (var n in a.Notes)
        {
            if (n.D < 0.12) continue;
            long b = (long)Math.Round(n.T / beat);
            if (!buckets.TryGetValue(b, out var cur) || n.D > cur.D)
                buckets[b] = n;
        }
        var notes = buckets.Values.OrderBy(n => n.T).ToList();

        // コード: 2拍未満の区間は前の区間に吸収(クローンしてから編集)
        var chords = new List<ChordSegment>();
        foreach (var c in a.Chords)
        {
            if (chords.Count > 0 && c.End - c.Start < beat * 1.9 &&
                chords[^1].End >= c.Start - 0.01)
            {
                chords[^1].End = c.End;
                continue;
            }
            chords.Add(new ChordSegment
            {
                Start = c.Start, End = c.End, Label = c.Label,
                Root = c.Root, Quality = c.Quality, Frets = c.Frets,
            });
        }

        return new AnalysisResult
        {
            File = a.File, Duration = a.Duration, Tempo = a.Tempo,
            Beats = a.Beats, Bars = a.Bars, Tuning = a.Tuning,
            Chords = chords, Notes = notes,
        };
    }
}
