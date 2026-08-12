namespace GuitarTrainer.Core.Analysis;

public enum Difficulty { Easy, Normal, Hard }

/// <summary>
/// 難易度に応じて譜面の密度を変える。
///   優しい: 難しい譜面を原本に、拍頭中心の音へ間引いて運指を再配置。コードは2拍単位
///   普通:   解析結果そのまま
///   難しい: データは同じだが判定が厳しくなる(GameSession 側)+スコア1.5倍
/// </summary>
public static class DifficultyFilter
{
    public static AnalysisResult Apply(AnalysisResult a, Difficulty d)
    {
        if (d != Difficulty.Easy) return a;

        double beat = a.Tempo > 40 ? 60.0 / a.Tempo : 0.5;
        var pulse = BuildPulse(a, beat);

        // 120 BPM を超える曲は毎拍だと初心者向けとして密すぎるため、2拍に1音。
        int stride = beat < 0.5 ? 2 : 1;
        var easyPulse = pulse.Where((_, i) => i % stride == 0).ToArray();
        var notes = SimplifyNotes(a.Notes, easyPulse, beat * stride, a.Duration);
        FretboardMapper.Assign(notes);

        // コード: 2拍ごとに、その区間を最も長く占める原譜コードを代表にする。
        var chords = SimplifyChords(a.Chords, pulse, beat, a.Duration);

        return new AnalysisResult
        {
            File = a.File, Duration = a.Duration, Tempo = a.Tempo,
            Beats = (double[])a.Beats.Clone(), Bars = (double[])a.Bars.Clone(),
            Tuning = (string[])a.Tuning.Clone(),
            Chords = chords, Notes = notes,
        };
    }

    static double[] BuildPulse(AnalysisResult a, double beat)
    {
        var detected = a.Beats.Where(t => t >= 0 && t <= a.Duration)
            .Distinct().OrderBy(t => t).ToArray();
        if (detected.Length < 2)
            return Enumerable.Range(0, Math.Max(1, (int)Math.Ceiling(a.Duration / beat)))
                .Select(i => i * beat).ToArray();

        // 検出開始前のイントロと末尾にも同じ位相の拍を補う。
        var pulse = new List<double>(detected);
        for (double t = detected[0] - beat; t >= 0; t -= beat) pulse.Add(t);
        for (double t = detected[^1] + beat; t < a.Duration; t += beat) pulse.Add(t);
        pulse.Sort();
        return pulse.ToArray();
    }

    static List<NoteEvent> SimplifyNotes(
        List<NoteEvent> source, double[] pulse, double pulseLength, double duration)
    {
        var notes = new List<NoteEvent>();
        var used = new HashSet<int>();
        double tolerance = Math.Min(0.30, pulseLength * 0.45);

        foreach (double t in pulse)
        {
            if (t >= duration - 0.05) continue;
            int best = -1;
            double bestScore = double.MaxValue;
            for (int i = 0; i < source.Count; i++)
            {
                var n = source[i];
                if (used.Contains(i) || n.D < 0.12) continue;
                double distance = Math.Abs(n.T - t);
                if (distance > tolerance) continue;

                // 拍への近さを最優先。同程度なら長く聞き取りやすい音を選ぶ。
                double score = distance - Math.Min(n.D, pulseLength) * 0.08;
                if (score < bestScore) { best = i; bestScore = score; }
            }

            if (best < 0) continue;
            used.Add(best);
            var picked = source[best];
            notes.Add(new NoteEvent
            {
                T = Math.Round(t, 3),
                D = Math.Round(Math.Min(duration - t,
                    Math.Clamp(picked.D, 0.18, pulseLength * 0.8)), 3),
                Midi = picked.Midi,
                Name = MusicNames.NoteName(picked.Midi),
            });
        }
        return notes;
    }

    static List<ChordSegment> SimplifyChords(
        List<ChordSegment> source, double[] pulse, double beat, double duration)
    {
        if (source.Count == 0 || pulse.Length == 0) return [];

        var boundaries = pulse.Where((_, i) => i % 2 == 0).ToList();
        if (boundaries.Count == 0 || boundaries[0] > 0.01) boundaries.Insert(0, 0);
        if (boundaries[^1] < duration) boundaries.Add(duration);

        var result = new List<ChordSegment>();
        for (int i = 0; i + 1 < boundaries.Count; i++)
        {
            double start = boundaries[i], end = Math.Min(duration, boundaries[i + 1]);
            if (end - start < beat * 0.5) continue;

            var picked = source.Select(c => new
                {
                    Chord = c,
                    Overlap = Math.Max(0, Math.Min(end, c.End) - Math.Max(start, c.Start)),
                })
                .OrderByDescending(x => x.Overlap)
                .FirstOrDefault();
            if (picked == null || picked.Overlap <= 0) continue;

            var c = picked.Chord;
            var frets = ChordShapes.ShapeFor(c.Root, c.Quality);
            var fingers = ChordShapes.FingersFor(c.Root, c.Quality);
            if (!ChordShapes.IsNaturalShape(frets, fingers)) continue;

            if (result.Count > 0 && result[^1].Root == c.Root &&
                result[^1].Quality == c.Quality && result[^1].End >= start - 0.01)
            {
                result[^1].End = end;
                continue;
            }
            result.Add(new ChordSegment
            {
                Start = start, End = end, Label = c.Label,
                Root = c.Root, Quality = c.Quality, Frets = frets,
            });
        }
        return result;
    }
}
