using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.Core.Learning;

/// <summary>レッスン教材 → 譜面(AnalysisResult)とお手本音源。最初の 1 小節はカウント。</summary>
public static class LessonBuilder
{
    /// <param name="fileKey">お手本音源のファイル名。毎回同じ名前に上書きし、cache/ にためない。</param>
    public static (AnalysisResult Result, string WavPath) Build(Lesson l, int bpm, string fileKey = "lesson")
    {
        var (r, end) = Score(l, bpm, repeat: true);
        return (r, PracticeExercises.Finish(r, bpm, l.BeatsPerBar, end, fileKey));
    }

    /// <summary>音源を作らず、1 回ぶんの譜面だけを作る(レッスン画面の図用)。</summary>
    public static AnalysisResult Preview(Lesson l)
    {
        var (r, end) = Score(l, l.Bpm, repeat: false);
        r.Duration = end;
        r.Keys[0].End = end;
        r.Respell();
        return r;
    }

    static (AnalysisResult Result, double End) Score(Lesson l, int bpm, bool repeat)
    {
        double beat = 60.0 / bpm, t = l.BeatsPerBar * beat;
        var notes = new List<NoteEvent>();
        var chords = new List<ChordSegment>();
        var (tonic, q) = TabScript.ParseChord(l.Key);

        void AddChord(double start, double end, string name)
        {
            var (root, quality) = TabScript.ParseChord(name);
            var c = new ChordSegment
            {
                Start = Math.Round(start, 3), End = Math.Round(end, 3), Root = root, Quality = quality,
                Frets = ChordShapes.ShapeFor(root, quality),
            };
            if (l.Shapes != null && l.Shapes.TryGetValue(name, out var shape)) (c.Frets, c.CustomFingers) = shape;
            chords.Add(c);
        }

        for (int k = 0; k < (repeat ? l.Times : 1); k++)
        {
            if (l.IsChordLesson)
                foreach (var name in l.Chords.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    AddChord(t, t + l.BeatsPerBar * beat, name);
                    t += l.BeatsPerBar * beat;
                }
            else
            {
                var s = TabScript.Parse(l.Tab, l.Swing);
                foreach (var n in s.Notes)
                {
                    n.T = Math.Round(t + n.T * beat, 3);
                    // 実際の音は次の音まで伸ばさず少し切る。奏法を測る音は長く残す
                    bool sustain = n.Technique is Technique.Bend or Technique.Vibrato;
                    n.D = Math.Round(n.D * beat * (sustain ? 0.92 : 0.7), 3);
                    notes.Add(n);
                }
                for (int i = 0; i < s.Chords.Count; i++)
                    AddChord(t + s.Chords[i].Start * beat,
                             t + (i + 1 < s.Chords.Count ? s.Chords[i + 1].Start : s.Beats) * beat, s.Chords[i].Name);
                t += s.Beats * beat;
            }
        }

        // ストロークは指板上の場所を持たないので、運指の計算から外す
        var pitched = notes.Where(n => !n.TimingOnly).ToList();
        FretboardMapper.Assign(pitched, new FingeringHint { KeepFrets = true });
        foreach (var n in notes.Where(n => n.TimingOnly)) (n.Midi, n.Hand) = (MusicNames.GuitarLow, 1);

        return (new AnalysisResult
        {
            File = l.Title, Notes = notes, Chords = chords,
            Keys = [new KeySegment { Tonic = tonic, Minor = q == "min" }],
            Scale = l.Scale, Quiz = l.Quiz, ShowPicking = l.ShowPicking,
        }, t);
    }
}
