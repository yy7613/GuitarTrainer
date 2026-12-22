using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;
using GuitarTrainer.Core.Game;

/// <summary>キー・移調・採譜・判定の自己検証(SelfTest から呼ばれる)。</summary>
static class SelfTestKeys
{
    static Action<bool, string, string> _check = null!;
    static void Check(bool ok, string name, string detail = "") => _check(ok, name, detail);

    public static readonly (string Name, Action Test)[] Parts =
    [
        ("theory", Theory), ("scales", ScaleMenus), ("keys", KeyDetection), ("transpose", Transposition),
        ("pitchshift", PitchShift), ("transcribe", Transcription), ("tab", Tab), ("import", Import),
        ("judge", MelodyJudge), ("chordjudge", ChordJudge),
    ];

    public static void Run(Action<bool, string, string> check, string? part = null)
    {
        _check = check;
        foreach (var (name, test) in Parts)
            if (part == null || part == name) test();
    }

    static void Theory()
    {
        Console.WriteLine("音楽理論:");
        Check(new MusicKey(5, false).SpellNote(70) == "Bb4" && new MusicKey(2, false).SpellNote(66) == "F#4",
              "調に合った綴り(F の Bb、D の F#)");
        Check(new MusicKey(9, true).Degree(60) == "b3" && new MusicKey(0, false).Degree(71) == "7", "度数");
        bool tones = true, natural = true;
        foreach (var q in ChordShapes.Qualities)
            for (int pc = 0; pc < 12; pc++)
            {
                var frets = ChordShapes.ShapeFor(pc, q);
                var pcs = Enumerable.Range(0, 6).Where(s => frets[s] >= 0)
                    .Select(s => MusicKey.Mod12(MusicNames.OpenStrings[s] + frets[s] - pc)).ToHashSet();
                var want = ChordShapes.Tones(q);
                if (!pcs.IsSubsetOf(want) || want.Any(w => w != 7 && !pcs.Contains(w))) { tones = false; Console.WriteLine($"    {pc} {q}: {string.Join(",", frets)}"); }
                if (!ChordShapes.IsNaturalShape(frets, ChordShapes.FingersFor(pc, q))) { natural = false; Console.WriteLine($"    {pc} {q} 運指"); }
            }
        Check(tones, "全コード種 × 12 キーの構成音");
        Check(natural, "全コード種 × 12 キーが無理のない運指");
    }

    static void ScaleMenus()
    {
        Console.WriteLine("スケール練習(8 種 × 12 キー × 4 か所):");
        int bad = 0, maxStep = 0, combos = 0;
        foreach (var scale in Scales.All)
            for (int tonic = 0; tonic < 12; tonic++)
                foreach (var form in Enum.GetValues<FretForm>())
                {
                    combos++;
                    var run = ScaleForms.Run(tonic, scale, form);
                    var notes = run.Select((m, i) => new NoteEvent { T = i, D = 0.5, Midi = m }).ToList();
                    ScaleForms.AssignFingering(notes, tonic, form);
                    var root = ScaleForms.RootAt(tonic, form);
                    bool ok = notes.Count >= 5 && notes.All(FretboardMapper.IsValid) &&
                              notes.All(n => scale.Contains(tonic, n.Midi)) &&
                              (notes[0].StringIndex, notes[0].Fret) == root &&
                              (form == FretForm.Low ? notes.All(n => n.Fret <= 5) : notes.All(n => n.Fret > 0)) &&
                              (form != FretForm.High || notes.All(n => n.Fret >= 10));
                    if (!ok && bad++ < 4)
                        Console.WriteLine($"    {scale.Id} {tonic} {form}: 根音 {root} → " +
                                          string.Join(" ", notes.Select(n => $"{6 - n.StringIndex}弦{n.Fret}")));
                    var segs = FretboardMapper.Segments(notes);
                    for (int i = 1; i < segs.Count; i++)
                        maxStep = Math.Max(maxStep, Math.Abs(segs[i].Hand - segs[i - 1].Hand));
                }
        Check(bad == 0, "音・ルートの場所・フレット範囲が正しい", $"{combos - bad}/{combos}");
        Check(maxStep <= 2, "手の移動は 1 回 2 フレット以内(ほぼ同じ場所で弾ける)", $"最大 {maxStep} フレット");

        // 6弦ルートの形は、キーを変えても同じ形の平行移動になる
        bool same = Scales.All.All(scale =>
        {
            string Shape(int tonic)
            {
                var n = ScaleForms.Run(tonic, scale, FretForm.Root6).Select((m, i) => new NoteEvent { T = i, D = 0.5, Midi = m }).ToList();
                ScaleForms.AssignFingering(n, tonic, FretForm.Root6);
                return string.Join(" ", n.Select(x => $"{x.StringIndex}:{x.Fret - n[0].Fret}"));
            }
            return Enumerable.Range(6, 7).Select(k => Shape(k % 12)).Distinct().Count() == 1;   // F#(2f)〜C(8f)
        });
        Check(same, "キーを変えても同じ形を横にずらすだけ(F#〜C)");
    }

    static readonly (int, string)[] Loop = [(0, "maj"), (7, "maj"), (9, "min"), (5, "maj")];
    static readonly (int, string)[] MinorLoop = [(0, "min"), (8, "maj"), (10, "maj"), (0, "min")];

    static List<ChordSegment> Chords(int tonic, bool minor, double from, int bars) =>
        [.. Enumerable.Range(0, bars).Select(i =>
        {
            var (o, q) = (minor ? MinorLoop : Loop)[i % 4];
            return new ChordSegment { Start = from + i * 2, End = from + i * 2 + 2, Root = MusicKey.Mod12(tonic + o), Quality = q };
        })];

    static void KeyDetection()
    {
        Console.WriteLine("調の推定:");
        int ok = 0;
        for (int k = 0; k < 12; k++)
            foreach (bool minor in new[] { false, true })
            {
                var keys = KeyEstimator.Estimate(Chords(k, minor, 0, 16), [], 32);
                if (keys.Count == 1 && keys[0].Key == new MusicKey(k, minor)) ok++;
            }
        Check(ok == 24, "24 調すべて", $"{ok}/24");

        var mod = Chords(0, false, 0, 24);
        mod.AddRange(Chords(1, false, 48, 16));
        var found = KeyEstimator.Estimate(mod, [], 80);
        Check(found.Count == 2 && found[0].Key == new MusicKey(0, false) && found[1].Key == new MusicKey(1, false) &&
              Math.Abs(found[1].Start - 48) <= 8, "半音上への転調とその位置",
              string.Join(" → ", found.Select(k => $"{k.Key.Label}@{k.Start:F0}s")));
    }

    static void Transposition()
    {
        Console.WriteLine("移調:");
        int[] doremi = [48, 50, 52, 53, 55, 57, 59, 60];
        var a = new AnalysisResult
        {
            Duration = 20, Tempo = 100, Chords = Chords(0, false, 0, 8),
            Notes = [.. doremi.Select((m, i) => new NoteEvent { T = i * 0.6, D = 0.4, Midi = m })],
        };
        FretboardMapper.Assign(a.Notes);
        a.Keys = [new KeySegment { End = 20, Tonic = 0 }];
        a.Respell();
        string before = a.ToJson();
        bool shape = true, valid = true;
        for (int k = 1; k <= 7; k++)
        {
            var t = Transposer.Apply(a, k);
            if (t.Notes.Zip(a.Notes).Any(p => p.First.StringIndex != p.Second.StringIndex || p.First.Fret != p.Second.Fret + k)) shape = false;
        }
        for (int k = -12; k <= 12; k++)
        {
            if (k == 0) continue;   // 0 は元の譜面をそのまま返す
            var t = Transposer.Apply(a, k);
            if (!t.Notes.All(FretboardMapper.IsValid) || t.Keys[0].Tonic != MusicKey.Mod12(k) ||
                t.Chords.Any(c => c.Frets.Length != 6)) valid = false;
        }
        Check(shape, "開放弦のドレミを +1〜+7 しても同じ形のまま");
        Check(valid, "−12〜+12 すべてで弾ける運指・調・コード");
        var up = Transposer.Apply(a, 10);
        Check(up.Chords[0].Label == "Bb" && up.Notes[0].Name.StartsWith("Bb"), "移調後の綴り(+10 = Bb)", up.Chords[0].Label);
        Check(a.ToJson() == before, "元の譜面を変更しない");
    }

    static void PitchShift()
    {
        Console.WriteLine("移調再生(速さはそのまま、音の高さだけ変える):");
        const int sr = 44100;
        foreach (var (semi, rate) in new[] { (0, 1.0), (1, 1.0), (5, 1.0), (-5, 1.0), (6, 0.5), (-6, 0.7) })
        {
            var y = new float[sr * 6];
            for (int i = 0; i < y.Length; i++) y[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 330 * i / sr));
            var w = new WsolaSampleProvider(new FloatArrayProvider(y, sr, 1));
            var p = new PitchShiftProvider(w, semi);
            w.Rate = rate / p.Ratio;
            double worst = 0;
            p.PositionMap += (frame, src) => worst = Math.Max(worst, Math.Abs(src - (double)frame / sr * rate));
            var o = new float[sr * 16];
            int total = 0, n;
            while ((n = p.Read(o, total, Math.Min(4410, o.Length - total))) > 0) total += n;
            var (f0, _, _) = new PitchDetectorMpm(sr).Detect(new ReadOnlySpan<float>(o, total / 2, 2048));
            double cents = 1200 * Math.Log2(f0 / (330 * Math.Pow(2, semi / 12.0)));
            double len = total / (double)y.Length * rate;
            Check(Math.Abs(cents) < 10 && Math.Abs(len - 1) < 0.03 && worst < 0.08,
                  $"{semi:+0;-0;0} 半音 / {rate:P0}", $"{cents:+0.0;-0.0} セント, 長さ比 {len:F3}, 位置ずれ最大 {worst * 1000:F0}ms");
        }
    }

    static void Transcription()
    {
        Console.WriteLine("採譜(全キーの詳細は bench):");
        foreach (var (index, min) in new[] { (0, 0.95), (1, 0.95), (2, 0.95), (3, 0.95), (5, 0.8), (6, 0.8), (7, 0.9) })
        {
            var fs = new double[3];
            Parallel.For(0, 3, i => fs[i] = Bench.Score(Bench.Cases[index], i * 4 + 1));
            Check(fs.Min() >= min, Bench.Cases[index].Name, $"C#/F/A で F={string.Join("/", fs.Select(f => f.ToString("F2")))}");
        }
    }

    static void Import()
    {
        Console.WriteLine("音源の取り込み:");
        string dir = Path.Combine(Path.GetTempPath(), "gt_import_" + Guid.NewGuid().ToString("N"));
        string src = Path.Combine(dir, "src"), lib = Path.Combine(dir, "lib");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(lib);
        try
        {
            string a = Path.Combine(src, "曲.wav");
            File.WriteAllText(a, "one");
            string first = GuitarTrainer.Core.SongLibrary.Import(a, lib), again = GuitarTrainer.Core.SongLibrary.Import(a, lib);
            File.WriteAllText(a, "two");
            string second = GuitarTrainer.Core.SongLibrary.Import(a, lib);
            Check(first == "曲.wav" && again == first && second == "曲 (2).wav" &&
                  File.ReadAllText(Path.Combine(lib, first)) == "one" && File.Exists(a),
                  "同じ曲は再利用、同名の別の曲は上書きせず (2) を付ける", $"{first} / {again} / {second}");
        }
        finally { Directory.Delete(dir, true); }
    }

    static void Tab()
    {
        Console.WriteLine("TAB 書き出し:");
        var a = new AnalysisResult
        {
            File = "t", Duration = 16, Tempo = 120, Beats = [.. Enumerable.Range(0, 32).Select(i => i * 0.5)],
            Notes = [.. Enumerable.Range(0, 60).Select(i => new NoteEvent { T = i * 0.25, D = 0.2, Midi = 64 + i % 5 })],
            Chords = Chords(0, false, 0, 8),
        };
        FretboardMapper.Assign(a.Notes);
        a.Keys = [new KeySegment { End = 16 }];
        a.Respell();
        var lines = TabWriter.Write(a).Split('\n');
        int digits = lines.Where(l => l.Length > 3 && "eBGDAE".Contains(l[0]) && l[2] == '|')
            .Sum(l => System.Text.RegularExpressions.Regex.Count(l[3..], @"\d+"));
        Check(digits == 60, "全ノートが TAB に載る", $"{digits}/60");
        Check(lines.Where(l => l.Contains(" |-")).Select(l => l.TrimEnd().Length).Distinct().Count() == 1, "6 本の弦の長さが揃う");
    }

    /// <summary>ノートごとに play(音) を 40ms 後に鳴らしたとして判定を最後まで回す。</summary>
    static GameSession Play(AnalysisResult a, Difficulty d, Func<NoteEvent, double?> play, double late = 0.04)
    {
        var s = new GameSession(a, d);
        for (double t = 0; t < a.Duration + 1; t += 0.016)
        {
            var cur = a.Notes.LastOrDefault(n => n.T + late <= t);
            double? midi = cur != null && t - cur.T - late < 0.3 ? play(cur) : null;
            double? onset = midi != null && t - cur!.T - late < 0.016 ? cur.T + late : null;
            s.JudgeMelody(t, midi, onset);
        }
        return s;
    }

    static void MelodyJudge()
    {
        Console.WriteLine("判定(単音):");
        var opt = new ExerciseOptions(90, 3, FretForm.High);   // Eb のハイポジション
        var (a, _) = PracticeExercises.Generate(PracticeExercises.All.First(x => x.Id == "scale-major"), opt);
        int n = a.Notes.Count;
        foreach (var d in Enum.GetValues<Difficulty>())
            Check(Play(a, d, x => x.Midi + 0.1).Perfects == n, $"{d}: Eb ハイポジションの正しい演奏は全部 PERFECT");
        var easy = Play(a, Difficulty.Easy, x => x.Midi - 12);
        var normal = Play(a, Difficulty.Normal, x => x.Midi - 12);
        var hard = Play(a, Difficulty.Hard, x => x.Midi - 12);
        Check(easy.Perfects == n && normal is { Perfects: 0 } && normal.Hits == n && hard.Hits == 0,
              "オクターブ違い: 優しい=不問 / 普通=GOOD 止まり / 難しい=MISS",
              $"{easy.Perfects} / {normal.Hits} / {hard.Hits}");
        var off = Play(a, Difficulty.Normal, x => x.Midi + 1);
        var tips = PracticeReport.Create(off, false);
        Check(off.Hits == 0 && tips.Tips.Any(t => t.Contains("1 フレット隣")) && tips.WeakSpan != null,
              "半音ずれは MISS になり、振り返りに原因が出る", string.Join(" | ", tips.Tips));
    }

    static void ChordJudge()
    {
        Console.WriteLine("判定(コード): 24 コードを合成して総当たり");
        const int sr = 48000;
        int correct = 0, wrong = 0, oldWrong = 0;
        var chroma = new double[24][];
        Parallel.For(0, 24, k =>
        {
            var frets = ChordShapes.ShapeFor(k / 2, k % 2 == 0 ? "maj" : "min");
            var mix = new float[LiveChroma.FrameSize];
            for (int s = 0; s < 6; s++)
            {
                if (frets[s] < 0) continue;
                // RenderPluck は 44.1kHz なので、48kHz で読んで正しい高さになるよう補正する
                var p = DemoSong.RenderPluck(MusicNames.MidiToHz(MusicNames.OpenStrings[s] + frets[s]) * 44100 / sr, 0.6);
                for (int i = 0; i < mix.Length; i++) mix[i] += 0.2f * p[6000 + i];
            }
            chroma[k] = LiveChroma.Compute(mix, sr)!;
        });
        for (int played = 0; played < 24; played++)
            for (int target = 0; target < 24; target++)
            {
                string q = target % 2 == 0 ? "maj" : "min";
                bool m = GameSession.ChordMatches(chroma[played], target / 2, q, 0.05);
                if (played == target) { if (m) correct++; }
                else
                {
                    if (m) wrong++;
                    if (LiveChroma.CosSim(chroma[played], LiveChroma.Template(target / 2, q)) > 0.5) oldWrong++;
                }
            }
        Check(correct >= 23, "弾いたコードを正解と判定", $"{correct}/24");
        Check(wrong <= 12, "違うコードを正解にしない", $"誤って正解 {wrong}/552(従来の基準なら {oldWrong})");
    }
}
