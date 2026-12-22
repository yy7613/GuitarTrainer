using GuitarTrainer.Core.Audio;
using NAudio.Wave;

namespace GuitarTrainer.Core.Analysis;

public enum ExerciseKind { Chord, Melody }

/// <summary>
/// 練習メニュー。Scale か Degrees を持つものはキーを選べる(UsesKey)。
/// Degrees はキーの主音からの半音数とコードの種類で、1 要素 = 1 小節。
/// </summary>
public sealed record ExerciseDef(string Id, string Title, string Desc, ExerciseKind Kind)
{
    public ScaleDef? Scale { get; init; }
    public (int Offset, string Quality)[]? Degrees { get; init; }
    public bool MinorKey { get; init; }
    public bool UsesKey => Scale != null || Degrees != null;
    public override string ToString() => Title;
}

/// <summary>メニューに対する選択。UsesKey でないメニューでは BPM だけが効く。</summary>
public sealed record ExerciseOptions(
    int Bpm, int Tonic = 0, FretForm Form = FretForm.Root6, ScalePattern Pattern = ScalePattern.UpDown);

/// <summary>
/// 練習ガイド。メニューを譜面(AnalysisResult)+ガイド音源
/// (メトロノーム+お手本のKarplus-Strong音)としてその場で合成し、
/// 既存のハイウェイ/指板/判定にそのまま流す。最初の1小節はカウントイン。
/// </summary>
public static class PracticeExercises
{
    static ExerciseDef ScaleMenu(ScaleDef s, string desc) =>
        new("scale-" + s.Id, "スケール: " + s.Name, desc, ExerciseKind.Melody) { Scale = s, MinorKey = s.Minor };

    static ExerciseDef Progression(string id, string title, string desc, bool minor, params (int, string)[] degrees) =>
        new("prog-" + id, "進行: " + title, desc, ExerciseKind.Chord) { Degrees = degrees, MinorKey = minor };

    public static readonly ExerciseDef[] All =
    [
        new("chord-gc",   "コード: G ↔ C",          "1小節ごとに G と C を切り替え", ExerciseKind.Chord),
        new("chord-gcd",  "コード: G → C → D",       "定番3コードを1小節ずつ",        ExerciseKind.Chord),
        new("chord-open", "コード: C→G→Am→Em",      "オープンコード4つの循環",       ExerciseKind.Chord),
        new("chord-f",    "コード: C→Am→F→G",       "バレーF入りステップアップ",     ExerciseKind.Chord),
        new("mel-chroma", "運指: クロマチック1234",   "各弦1〜4フレットを往復",        ExerciseKind.Melody),
        new("mel-doremi", "メロディー: ドレミ往復",    "Cメジャースケール1オクターブ",  ExerciseKind.Melody),
        new("mel-penta",  "メロディー: Aマイナーペンタ", "5フレットBOX1を上下",        ExerciseKind.Melody),
        ScaleMenu(Scales.Major, "全キーの基本。同じ形を横にずらせば別のキーになる"),
        ScaleMenu(Scales.Minor, "短調の基本"),
        ScaleMenu(Scales.MinorPenta, "ロック・ブルースのソロの土台"),
        ScaleMenu(Scales.MajorPenta, "明るいソロの土台"),
        ScaleMenu(Scales.Blues, "マイナーペンタ+b5"),
        ScaleMenu(Scales.HarmonicMinor, "短調の V7 で使う。7度が半音高い"),
        ScaleMenu(Scales.Dorian, "マイナーで6度が明るい"),
        ScaleMenu(Scales.Mixolydian, "メジャーで7度が低い"),
        Progression("1564", "I–V–vi–IV", "ポップスの定番循環", false, (0, "maj"), (7, "maj"), (9, "min"), (5, "maj")),
        Progression("4536", "IV–V–iii–vi", "王道進行", false, (5, "maj"), (7, "maj"), (4, "min"), (9, "min")),
        Progression("1645", "I–vi–IV–V", "バラードの定番", false, (0, "maj"), (9, "min"), (5, "maj"), (7, "maj")),
        Progression("251", "ii7–V7–Imaj7", "ツーファイブワン(セブンス)", false, (2, "m7"), (7, "7"), (0, "maj7"), (0, "maj7")),
        Progression("m167", "i–VI–VII–i", "マイナーロックの定番", true, (0, "min"), (8, "maj"), (10, "maj"), (0, "min")),
        Progression("blues", "12小節ブルース", "I7・IV7・V7", false,
            (0, "7"), (0, "7"), (0, "7"), (0, "7"), (5, "7"), (5, "7"), (0, "7"), (0, "7"), (7, "7"), (5, "7"), (0, "7"), (7, "7")),
    ];

    const int Sr = 44100;

    static readonly Dictionary<string, (int Root, string Quality)> ChordMap = new()
    {
        ["C"] = (0, "maj"), ["D"] = (2, "maj"), ["Em"] = (4, "min"), ["F"] = (5, "maj"),
        ["G"] = (7, "maj"), ["Am"] = (9, "min"),
    };

    /// <summary>キーを変えられない固定メニューの調。</summary>
    static MusicKey FixedKey(string id) => id switch
    {
        "chord-gc" or "chord-gcd" => new(7, false),
        "mel-penta" => new(9, true),
        _ => new(0, false),
    };

    public static (AnalysisResult Result, string WavPath) Generate(ExerciseDef def, int bpm) =>
        Generate(def, new ExerciseOptions(bpm));

    public static (AnalysisResult Result, string WavPath) Generate(ExerciseDef def, ExerciseOptions opt)
    {
        double beat = 60.0 / opt.Bpm;
        var notes = new List<NoteEvent>();
        var chords = new List<ChordSegment>();
        double t = 4 * beat;   // カウントイン1小節
        var key = def.UsesKey ? new MusicKey(opt.Tonic, def.MinorKey) : FixedKey(def.Id);
        string title = def.UsesKey ? $"{key.Spell(key.Tonic)} {def.Title}" : def.Title;
        string fileKey = $"{def.Id}_{opt.Bpm}";   // キー違いは上書き(cache/ が際限なく増えないように)

        (int Root, string Quality)[] progression = [];
        switch (def.Id)
        {
            case "chord-gc":
                progression = Named(6, "G", "C");
                break;
            case "chord-gcd":
                progression = Named(3, "G", "C", "D", "G");
                break;
            case "chord-open":
                progression = Named(3, "C", "G", "Am", "Em");
                break;
            case "chord-f":
                progression = Named(3, "C", "Am", "F", "G");
                break;
            case "mel-chroma":
                for (int s = 0; s < 6; s++)
                    for (int f = 1; f <= 4; f++)
                        AddNote(notes, ref t, beat, s, f, hand: 1);
                for (int s = 5; s >= 0; s--)
                    for (int f = 4; f >= 1; f--)
                        AddNote(notes, ref t, beat, s, f, hand: 1);
                break;
            case "mel-doremi":
            {
                (int S, int F)[] up =
                    [(1, 3), (2, 0), (2, 2), (2, 3), (3, 0), (3, 2), (4, 0), (4, 1)];
                foreach (var (s, f) in up) AddNote(notes, ref t, beat, s, f, hand: 1);
                foreach (var (s, f) in up.Reverse().Skip(1)) AddNote(notes, ref t, beat, s, f, hand: 1);
                break;
            }
            case "mel-penta":
            {
                (int S, int F)[] up =
                    [(0, 5), (0, 8), (1, 5), (1, 7), (2, 5), (2, 7),
                     (3, 5), (3, 7), (4, 5), (4, 8), (5, 5), (5, 8)];
                foreach (var (s, f) in up) AddNote(notes, ref t, beat, s, f, hand: 5);
                foreach (var (s, f) in up.Reverse().Skip(1)) AddNote(notes, ref t, beat, s, f, hand: 5);
                break;
            }
        }
        if (def.Scale is { } scale)
        {
            title += $"({ScaleForms.Name(opt.Form)}・{ScaleForms.Name(opt.Pattern)})";
            var order = ScaleForms.Order(ScaleForms.Run(opt.Tonic, scale, opt.Form), opt.Pattern, Random.Shared);
            // 音数の多いパターンは 8 分音符
            double step = opt.Pattern is ScalePattern.Thirds or ScalePattern.Fours ? beat / 2 : beat;
            foreach (int m in order)
            {
                notes.Add(new NoteEvent { T = Math.Round(t, 3), D = Math.Round(step * 0.5, 3), Midi = m });
                t += step;
            }
            ScaleForms.AssignFingering(notes, opt.Tonic, opt.Form);
        }
        if (def.Degrees is { } degrees)
        {
            int times = Math.Max(1, 12 / degrees.Length);
            progression = [.. Enumerable.Repeat(degrees, times).SelectMany(d => d)
                .Select(d => (MusicKey.Mod12(opt.Tonic + d.Offset), d.Quality))];
        }

        foreach (var (root, quality) in progression)
        {
            chords.Add(new ChordSegment
            {
                Start = Math.Round(t, 3),
                End = Math.Round(t + 4 * beat, 3),
                Root = root,
                Quality = quality,
                Frets = ChordShapes.ShapeFor(root, quality),
            });
            t += 4 * beat;
        }

        var result = new AnalysisResult
        {
            File = title,
            Chords = chords,
            Notes = notes,
            Keys = [new KeySegment { Tonic = key.Tonic, Minor = key.Minor }],
            Scale = def.Scale ?? (def.Id == "mel-penta" ? Scales.MinorPenta : null),
        };
        return (result, Finish(result, opt.Bpm, 4, t, fileKey));
    }

    /// <summary>
    /// 譜面(秒単位のノートとコード)に拍・調などを補い、ガイド音源を cache/ に書き出してパスを返す。
    /// レッスン教材(LessonBuilder)と共用。end は最後の音の終わり。
    /// </summary>
    public static string Finish(AnalysisResult result, int bpm, int beatsPerBar, double end, string fileKey)
    {
        double beat = 60.0 / bpm, duration = end + 2 * beat;
        var beats = new List<double>();
        for (double b = 0; b < duration; b += beat) beats.Add(Math.Round(b, 3));
        result.Duration = Math.Round(duration, 3);
        result.Tempo = bpm;
        result.Beats = [.. beats];
        result.Bars = [.. beats.Where((_, i) => i % beatsPerBar == 0)];
        result.Tuning = MusicNames.OpenStrings.Select(MusicNames.NoteName).ToArray();
        result.Version = AnalysisResult.CurrentVersion;
        result.IsExercise = true;
        foreach (var k in result.Keys) k.End = duration;
        result.Respell();

        // ---- ガイド音源(クリック+お手本音)
        var mix = new float[(int)(Sr * duration) + Sr];
        for (int i = 0; i < beats.Count; i++)
            AddClick(mix, beats[i], accent: i % beatsPerBar == 0);
        for (int i = 0; i < result.Notes.Count; i++)
            AddGuideNote(mix, result, i, beat);
        if (!result.Notes.Any(n => n.TimingOnly))   // ストローク教材ではストロークがコードを鳴らす
            foreach (var c in result.Chords)
            {
                // 単音の教材では、コードは伴奏として小さく鳴らす
                float level = result.Notes.Count > 0 ? 0.10f : 0.30f;
                AddStrum(mix, c.Frets, c.Start, Math.Min(beat * 3.5, c.End - c.Start), level);
                if (c.End - c.Start > 3.5 * beat) AddStrum(mix, c.Frets, c.Start + 2 * beat, beat * 1.6, level * 0.6f);
            }
        float peak = mix.Max(Math.Abs);
        if (peak > 0)
            for (int i = 0; i < mix.Length; i++) mix[i] *= 0.85f / peak;

        var path = Path.Combine(ProjectPaths.Cache, $"practice_{fileKey}.wav");
        using (var w = new WaveFileWriter(path, new WaveFormat(Sr, 16, 1)))
            w.WriteSamples(mix, 0, mix.Length);
        return path;
    }

    static void AddGuideNote(float[] mix, AnalysisResult r, int index, double beat)
    {
        var n = r.Notes[index];
        double hz = MusicNames.MidiToHz(n.Midi);
        switch (n.Technique)
        {
            case Technique.Strum:
                if (r.Chords.LastOrDefault(c => c.Start <= n.T + 0.01) is { } chord)
                    AddStrum(mix, chord.Frets, n.T, Math.Max(0.12, n.D), n.PickUp ? 0.16f : 0.24f, n.PickUp);
                break;
            case Technique.Brush:
            {
                var rng = new Random(index);
                int a = (int)(n.T * Sr);
                for (int i = 0; i < 2200 && a + i < mix.Length; i++)
                    mix[a + i] += (float)((rng.NextDouble() - 0.5) * 0.45 * Math.Exp(-i / 350.0));
                break;
            }
            case Technique.Bend:
                Mix(mix, DemoSong.RenderGlide(hz, n.D * 1.05, s => n.Bend * Math.Clamp((s - 0.08) / 0.16, 0, 1)), n.T, 0.5f);
                break;
            case Technique.Vibrato:
                Mix(mix, DemoSong.RenderGlide(hz, n.D * 1.05,
                    s => 0.35 * Math.Clamp((s - 0.15) / 0.2, 0, 1) * (1 - Math.Cos(2 * Math.PI * 5 * s)) / 2 * 1.4), n.T, 0.5f);
                break;
            case Technique.Slide when index > 0:
            {
                double from = r.Notes[index - 1].Midi - n.Midi;
                Mix(mix, DemoSong.RenderGlide(hz, n.D * 1.05, s => from * (1 - Math.Clamp(s / 0.06, 0, 1))), n.T, 0.4f);
                break;
            }
            case Technique.PalmMute:
            {
                var p = DemoSong.RenderPluck(hz, 0.22);
                float low = 0;
                for (int i = 0; i < p.Length; i++)
                    p[i] = (low += 0.12f * (p[i] - low)) * 2.2f * (float)Math.Exp(-i / 3500.0);
                Mix(mix, p, n.T, 0.6f);
                break;
            }
            default:
                AddPluck(mix, hz, n.T, Math.Min(n.D * 1.7, n.D + beat * 0.35), n.IsLegato ? 0.35f : 0.5f);
                break;
        }
    }

    static void Mix(float[] mix, float[] p, double t, float level)
    {
        int a = (int)(t * Sr);
        for (int i = 0; i < p.Length && a + i < mix.Length; i++) mix[a + i] += p[i] * level;
    }

    static (int, string)[] Named(int times, params string[] names) =>
        [.. Enumerable.Repeat(names, times).SelectMany(x => x).Select(n => ChordMap[n])];

    /// <summary>弦・フレット・ポジション(人差し指のフレット)を明示して1音追加。</summary>
    static void AddNote(List<NoteEvent> notes, ref double t, double beat, int s, int f, int hand)
    {
        int midi = MusicNames.OpenStrings[s] + f;
        notes.Add(new NoteEvent
        {
            T = Math.Round(t, 3),
            D = Math.Round(beat * 0.5, 3),
            Midi = midi,
            StringIndex = s,
            Fret = f,
            Hand = hand,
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

    static void AddStrum(float[] mix, int[] frets, double t, double dur, float level, bool up = false)
    {
        for (int s = 0; s < 6; s++)
        {
            if (frets[s] < 0) continue;
            AddPluck(mix, MusicNames.MidiToHz(MusicNames.OpenStrings[s] + frets[s]),
                     t + 0.012 * (up ? 5 - s : s), dur, level);
        }
    }
}
