using GuitarTrainer.Core.Audio;
using NAudio.Wave;

namespace GuitarTrainer.Core.Analysis;

public enum ExerciseKind { Chord, Melody }

public sealed record ExerciseDef(string Id, string Title, string Desc, ExerciseKind Kind)
{
    public override string ToString() => Title;
}

/// <summary>
/// 初心者向け練習ガイド。メニューを譜面(AnalysisResult)+ガイド音源
/// (メトロノーム+お手本のKarplus-Strong音)としてその場で合成し、
/// 既存のハイウェイ/指板/判定にそのまま流す。最初の1小節はカウントイン。
/// </summary>
public static class PracticeExercises
{
    public static readonly ExerciseDef[] All =
    [
        new("chord-gc",   "コード: G ↔ C",          "1小節ごとに G と C を切り替え", ExerciseKind.Chord),
        new("chord-gcd",  "コード: G → C → D",       "定番3コードを1小節ずつ",        ExerciseKind.Chord),
        new("chord-open", "コード: C→G→Am→Em",      "オープンコード4つの循環",       ExerciseKind.Chord),
        new("chord-f",    "コード: C→Am→F→G",       "バレーF入りステップアップ",     ExerciseKind.Chord),
        new("mel-chroma", "運指: クロマチック1234",   "各弦1〜4フレットを往復",        ExerciseKind.Melody),
        new("mel-doremi", "メロディー: ドレミ往復",    "Cメジャースケール1オクターブ",  ExerciseKind.Melody),
        new("mel-penta",  "メロディー: Aマイナーペンタ", "5フレットBOX1を上下",        ExerciseKind.Melody),
    ];

    const int Sr = 44100;

    static readonly Dictionary<string, (int Root, string Quality)> ChordMap = new()
    {
        ["C"] = (0, "maj"), ["D"] = (2, "maj"), ["Em"] = (4, "min"), ["F"] = (5, "maj"),
        ["G"] = (7, "maj"), ["Am"] = (9, "min"),
    };

    public static (AnalysisResult Result, string WavPath) Generate(ExerciseDef def, int bpm)
    {
        double beat = 60.0 / bpm;
        var notes = new List<NoteEvent>();
        var chords = new List<ChordSegment>();
        double t = 4 * beat;   // カウントイン1小節

        string[] progression = [];
        switch (def.Id)
        {
            case "chord-gc":
                progression = [.. Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? "G" : "C")];
                break;
            case "chord-gcd":
                progression = [.. Enumerable.Repeat(new[] { "G", "C", "D", "G" }, 3).SelectMany(x => x)];
                break;
            case "chord-open":
                progression = [.. Enumerable.Repeat(new[] { "C", "G", "Am", "Em" }, 3).SelectMany(x => x)];
                break;
            case "chord-f":
                progression = [.. Enumerable.Repeat(new[] { "C", "Am", "F", "G" }, 3).SelectMany(x => x)];
                break;
            case "mel-chroma":
                for (int s = 0; s < 6; s++)
                    for (int f = 1; f <= 4; f++)
                        AddNote(notes, ref t, beat, s, f);
                for (int s = 5; s >= 0; s--)
                    for (int f = 4; f >= 1; f--)
                        AddNote(notes, ref t, beat, s, f);
                break;
            case "mel-doremi":
            {
                (int S, int F)[] up =
                    [(1, 3), (2, 0), (2, 2), (2, 3), (3, 0), (3, 2), (4, 0), (4, 1)];
                foreach (var (s, f) in up) AddNote(notes, ref t, beat, s, f);
                foreach (var (s, f) in up.Reverse().Skip(1)) AddNote(notes, ref t, beat, s, f);
                break;
            }
            case "mel-penta":
            {
                (int S, int F)[] up =
                    [(0, 5), (0, 8), (1, 5), (1, 7), (2, 5), (2, 7),
                     (3, 5), (3, 7), (4, 5), (4, 8), (5, 5), (5, 8)];
                foreach (var (s, f) in up) AddNote(notes, ref t, beat, s, f);
                foreach (var (s, f) in up.Reverse().Skip(1)) AddNote(notes, ref t, beat, s, f);
                break;
            }
        }

        foreach (var name in progression)
        {
            var (root, quality) = ChordMap[name];
            chords.Add(new ChordSegment
            {
                Start = Math.Round(t, 3),
                End = Math.Round(t + 4 * beat, 3),
                Label = name,
                Root = root,
                Quality = quality,
                Frets = ChordShapes.ShapeFor(root, quality),
            });
            t += 4 * beat;
        }

        double duration = t + 2 * beat;
        var beats = new List<double>();
        for (double b = 0; b < duration; b += beat) beats.Add(Math.Round(b, 3));
        var bars = beats.Where((_, i) => i % 4 == 0).ToArray();

        var result = new AnalysisResult
        {
            File = def.Title,
            Duration = Math.Round(duration, 3),
            Tempo = bpm,
            Beats = [.. beats],
            Bars = bars,
            Tuning = MusicNames.OpenStrings.Select(MusicNames.NoteName).ToArray(),
            Chords = chords,
            Notes = notes,
        };

        // ---- ガイド音源(クリック+お手本音)
        var mix = new float[(int)(Sr * duration) + Sr];
        for (int i = 0; i < beats.Count; i++)
            AddClick(mix, beats[i], accent: i % 4 == 0);
        foreach (var n in notes)
            AddPluck(mix, MusicNames.MidiToHz(n.Midi), n.T, beat * 0.85, 0.5f);
        foreach (var c in chords)
        {
            AddStrum(mix, c.Frets, c.Start, beat * 3.5, 0.30f);
            AddStrum(mix, c.Frets, c.Start + 2 * beat, beat * 1.6, 0.18f);
        }
        float peak = mix.Max(Math.Abs);
        if (peak > 0)
            for (int i = 0; i < mix.Length; i++) mix[i] *= 0.85f / peak;

        var path = Path.Combine(ProjectPaths.Cache, $"practice_{def.Id}_{bpm}.wav");
        using (var w = new WaveFileWriter(path, new WaveFormat(Sr, 16, 1)))
            w.WriteSamples(mix, 0, mix.Length);
        return (result, path);
    }

    static void AddNote(List<NoteEvent> notes, ref double t, double beat, int s, int f)
    {
        int midi = MusicNames.OpenStrings[s] + f;
        notes.Add(new NoteEvent
        {
            T = Math.Round(t, 3),
            D = Math.Round(beat * 0.5, 3),
            Midi = midi,
            StringIndex = s,
            Fret = f,
            Name = MusicNames.NoteName(midi),
        });
        t += beat;
    }

    static void AddClick(float[] mix, double t, bool accent)
    {
        int n = (int)(0.02 * Sr);
        int a = (int)(t * Sr);
        double freq = accent ? 1568 : 1046;
        double amp = accent ? 0.5 : 0.32;
        for (int i = 0; i < n && a + i < mix.Length; i++)
            mix[a + i] += (float)(Math.Sin(2 * Math.PI * freq * i / Sr) * (1.0 - (double)i / n) * amp);
    }

    static void AddPluck(float[] mix, double freq, double t, double dur, float level)
    {
        var p = DemoSong.RenderPluck(freq, dur);
        int a = (int)(t * Sr);
        for (int i = 0; i < p.Length && a + i < mix.Length; i++)
            mix[a + i] += p[i] * level;
    }

    static void AddStrum(float[] mix, int[] frets, double t, double dur, float level)
    {
        for (int s = 0; s < 6; s++)
        {
            if (frets[s] < 0) continue;
            AddPluck(mix, MusicNames.MidiToHz(MusicNames.OpenStrings[s] + frets[s]),
                     t + 0.012 * s, dur, level);
        }
    }
}
