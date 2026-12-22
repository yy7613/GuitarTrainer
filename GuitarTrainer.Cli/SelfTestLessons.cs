using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;
using GuitarTrainer.Core.Game;
using GuitarTrainer.Core.Learning;

/// <summary>レッスン教材・奏法判定・学習記録の自己検証。</summary>
static class SelfTestLessons
{
    static Action<bool, string, string> _check = null!;
    static void Check(bool ok, string name, string detail = "") => _check(ok, name, detail);

    public static readonly (string Name, Action Test)[] Parts =
        [("lessons", Content), ("lessonaudio", LessonAudio), ("technique", TechniqueJudge), ("strum", Strum), ("progress", ProgressRules)];

    public static void Run(Action<bool, string, string> check, string? part)
    {
        _check = check;
        foreach (var (name, test) in Parts)
            if (part == null || part == name) test();
    }

    static void Content()
    {
        Console.WriteLine($"レッスン教材({Curriculum.Tracks.Length} コース {Curriculum.All.Count()} レッスン):");
        Check(Curriculum.All.Select(l => l.Id).Distinct().Count() == Curriculum.All.Count(), "ID が重複しない");
        int bad = 0;
        void Bad(Lesson l, string why) { bad++; Console.WriteLine($"    {l.Id} {l.Title}: {why}"); }
        foreach (var l in Curriculum.All)
        {
            if (l.Steps.Length < 2 || l.Goal == "" || l.GoalBpm < l.Bpm) Bad(l, "説明か BPM が足りない");
            if ((l.Tab == "") == (l.Chords == "")) Bad(l, "Tab と Chords はどちらか一方");
            if (l.Tab != "")
            {
                // | で区切った各小節の長さが拍子と合うか(書き間違いの検出)
                int bar = 0;
                string state = "";
                foreach (var b in l.Tab.Split('|'))
                {
                    bar++;
                    var last = b.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(x => x.Contains(':'));
                    double beats = TabScript.Parse(state == "" ? b : $"r{state} {b}").Beats - (state == "" ? 0 : TabScript.Parse($"r{state}").Beats);
                    // 6/8 と 3/8 の教材は 3 拍・1.5 拍の小節を許す
                    double want = l.BeatsPerBar;
                    if (Math.Abs(beats % want) > 1e-6 && !(l.BeatsPerBar == 3 && Math.Abs(beats % 1.5) < 1e-6)) Bad(l, $"{bar} 小節目が {beats} 拍");
                    if (last != null) state = last[last.IndexOf(':')..];
                }
            }
            var r = LessonBuilder.Preview(l);
            foreach (var n in r.Notes.Where(n => !n.TimingOnly))
                if (!FretboardMapper.IsValid(n)) { Bad(l, $"弾けない音 {n.Name}"); break; }
            foreach (var c in r.Chords)
                if (!ChordShapes.IsNaturalShape(c.Frets, c.Fingers) ||
                    Enumerable.Range(0, 6).Any(s => c.Frets[s] >= 0 && !ChordShapes.Tones(c.Quality)
                        .Contains(MusicKey.Mod12(MusicNames.OpenStrings[s] + c.Frets[s] - c.Root)))) { Bad(l, $"フォーム {c.Label}"); break; }
            // ピッキングしない音は、同じ弦の別の音に続いていなければ鳴らせない
            for (int i = 0; i < r.Notes.Count; i++)
            {
                var n = r.Notes[i];
                if (!n.IsLegato || n.Technique == Technique.Tap) continue;
                bool ok = i > 0 && r.Notes[i - 1].StringIndex == n.StringIndex && n.Technique switch
                {
                    Technique.Hammer => r.Notes[i - 1].Fret < n.Fret,
                    Technique.Pull => r.Notes[i - 1].Fret > n.Fret,
                    _ => r.Notes[i - 1].Fret != n.Fret,
                };
                if (!ok) { Bad(l, $"{i + 1} 音目の {n.Technique} がつながらない"); break; }
            }
        }
        Check(bad == 0, "小節の長さ・運指・コード・奏法のつながり");
        Check(Curriculum.Goals.All(g => Curriculum.Path(g.Id).Distinct().Count() == Curriculum.All.Count()), "どの目標でも全レッスンを 1 回ずつ通る");
    }

    static void LessonAudio()
    {
        Console.WriteLine("お手本音源: 教材の音とタイミングで鳴るか(ピッチ検出で逆算)");
        foreach (var id in new[] { "t-hammer", "t-slide", "t-bend2", "r-hall", "f-map6" })
        {
            var l = Curriculum.Find(id)!;
            var (r, wav) = LessonBuilder.Build(l, l.Bpm, "test_audio");
            var y = AudioDecoder.DecodeMono(wav, 44100);
            var det = new PitchDetectorMpm(44100);
            int ok = 0;
            foreach (var n in r.Notes)
            {
                // クリック音(拍頭 20ms)を避けて測る。チョーキングは上がり切った高さ
                int at = (int)((n.T + (n.Technique == Technique.Bend ? 0.4 : Math.Min(0.1, n.D * 0.5))) * 44100);
                var (f0, _, _) = det.Detect(new ReadOnlySpan<float>(y, at, 2048));
                double d = f0 > 0 ? MusicNames.HzToMidi(f0) - n.Midi - n.Bend : 99;
                if (Math.Abs(d - 12 * Math.Round(d / 12)) < 0.35) ok++;
            }
            Check(ok >= 0.95 * r.Notes.Count, l.Title, $"{ok}/{r.Notes.Count}");
        }
    }

    /// <summary>pitch(ノート, 経過秒) の高さで弾いたとして判定を最後まで回す。</summary>
    static GameSession Play(AnalysisResult a, Func<NoteEvent, double, double> pitch)
    {
        var s = new GameSession(a);
        for (double t = 0; t < a.Duration + 1; t += 0.016)
        {
            var cur = a.Notes.LastOrDefault(n => n.T + 0.02 <= t);
            double since = cur == null ? 0 : t - cur.T - 0.02;
            s.JudgeMelody(t, cur != null && since < cur.D ? pitch(cur, since) : null,
                cur != null && since < 0.016 ? cur.T + 0.02 : null);
        }
        return s;
    }

    static void TechniqueJudge()
    {
        Console.WriteLine("奏法の判定:");
        var bend = LessonBuilder.Build(Curriculum.Find("t-bend2")!, 60, "test_tech").Result;
        var good = Play(bend, (n, t) => n.Midi + n.Bend * Math.Clamp(t / 0.3, 0, 1));
        var flat = Play(bend, (n, t) => n.Midi + 0.5 * n.Bend * Math.Clamp(t / 0.3, 0, 1));
        int total = bend.Notes.Count(n => n.Bend > 0);
        Check(good.Tech.Count(x => x.Ok) == total && good.LessonScore(false) is { Accuracy: > 0.99, Coverage: > 0.99 }, "全音チョーキング成功", $"{good.Tech.Count(x => x.Ok)}/{total}");
        Check(flat.Tech.Count(x => x.Ok) == 0 && flat.LessonScore(false).Accuracy < Progress.PassAccuracy &&
              PracticeReport.Create(flat, false).Tips.Any(t => t.Contains("上げ足りない")), "半分しか上がらなければ失敗と助言", $"精度 {flat.LessonScore(false).Accuracy:P0}");
        var vib = LessonBuilder.Build(Curriculum.Find("t-vib")!, 55, "test_tech").Result;
        var wave = Play(vib, (n, t) => n.Midi + 0.2 * (1 - Math.Cos(2 * Math.PI * 4 * t)));
        var still = Play(vib, (n, t) => n.Midi + 0.02 * Math.Sin(40 * t));
        Check(wave.Tech.All(x => x.Ok) && still.Tech.All(x => !x.Ok), "ビブラートの有無を区別", $"{wave.Tech.Count(x => x.Ok)} / {still.Tech.Count(x => x.Ok)}");
    }

    static void Strum()
    {
        Console.WriteLine("ストロークの検出(合成したストロークを入力と同じ手順で判定):");
        foreach (var (id, bpm) in new[] { ("b-strum4", 100), ("b-strum8", 90), ("b-pattern", 90), ("t-cut", 70), ("r-punk", 120) })
        {
            var l = Curriculum.Find(id)!;
            var a = LessonBuilder.Build(l, bpm, "test_strum").Result;
            // クリックの入らない、演奏だけの音を作る
            var mix = new float[(int)(48000 * (a.Duration + 1))];
            var rng = new Random(1);
            foreach (var n in a.Notes)
            {
                int at = (int)(n.T * 48000);
                if (n.Technique == Technique.Brush)
                {
                    for (int i = 0; i < 2400; i++) mix[at + i] += (float)((rng.NextDouble() - 0.5) * 0.3 * Math.Exp(-i / 400.0));
                    continue;
                }
                var c = a.Chords.Last(x => x.Start <= n.T + 0.01);
                for (int s = 0; s < 6; s++)
                {
                    if (c.Frets[s] < 0) continue;
                    var p = DemoSong.RenderPluck(MusicNames.MidiToHz(MusicNames.OpenStrings[s] + c.Frets[s]) * 44100 / 48000, 1.2);
                    int from = at + 400 * (n.PickUp ? 5 - s : s);
                    for (int i = 0; i < p.Length && from + i < mix.Length; i++) mix[from + i] += 0.12f * p[i];
                }
            }
            GameSession Run()
            {
                var ses = new GameSession(a);
                var det = new OnsetDetector();
                var mpm = new PitchDetectorMpm(48000);
                for (int pos = 0; pos + 2048 < mix.Length; pos += 1024)
                {
                    double t = (pos + 2048) / 48000.0;
                    var frame = new ReadOnlySpan<float>(mix, pos, 2048);
                    var (f0, _, rms) = mpm.Detect(frame);
                    var o = det.Process(frame, f0, rms, (long)(t * 1000));
                    ses.JudgeMelody(t - 0.02, f0 > 0 ? MusicNames.HzToMidi(f0) : null, o.Note ? t - 0.02 : null, o.Strum ? t - 0.02 : null);
                }
                return ses;
            }
            var s1 = Run();
            Check(s1.Accuracy >= 0.9, $"{l.Title}({bpm} BPM)", $"HIT {s1.Hits}/{a.Notes.Count}");
        }

        // 1 回鳴らして伸ばしただけで、何度も弾いたことにならないか
        var ring = new float[48000 * 4];
        foreach (int m in new[] { 40, 47, 52, 55, 59, 64 })
        {
            var p = DemoSong.RenderPluck(MusicNames.MidiToHz(m), 3.5);
            for (int i = 0; i < p.Length; i++) ring[4800 + i] += 0.12f * p[i];
        }
        var od = new OnsetDetector();
        var mp = new PitchDetectorMpm(48000);
        int count = 0;
        for (int pos = 0; pos + 2048 < ring.Length; pos += 1024)
        {
            var f = new ReadOnlySpan<float>(ring, pos, 2048);
            var (f0, _, rms) = mp.Detect(f);
            if (od.Process(f, f0, rms, pos / 48).Strum) count++;
        }
        Check(count is >= 1 and <= 2, "伸びている和音を弾き直しと数えない", $"{count} 回");
    }

    static void ProgressRules()
    {
        Console.WriteLine("学習の記録:");
        string path = Path.Combine(Path.GetTempPath(), $"gt_progress_{Guid.NewGuid():N}.json");
        try
        {
            var p = Progress.Load(path);
            var d = new DateOnly(2030, 1, 1);
            var plan = p.Today(d);
            var first = plan[0];
            Check(plan.Count == 1 && first is { Label: "新しい", Lesson.Id: "f-open" }, "最初の日は最初のレッスンだけ");
            Check(p.Record(first.Lesson, 0.5, 50, d) == 0 && p.Next() == first.Lesson, "不合格なら同じレッスンのまま");
            Check(p.Record(first.Lesson, 0.96, 50, d) == 3 && p.Next()!.Id == "b-1st", "合格で次へ(2 コースを交互に)");
            Check(p.SuggestBpm(first.Lesson) == 60, "合格した速さ +10 BPM を勧める");
            Check(p.Today(d).All(x => x.Lesson != first.Lesson) && p.Today(d.AddDays(1)).Any(x => x is { Label: "復習" } && x.Lesson == first.Lesson), "翌日に復習が出る");
            p.Record(first.Lesson, 0.9, 50, d.AddDays(1));
            Check(p.Lessons["f-open"].Due == d.AddDays(4) && p.StarsOf(first.Lesson) == 3, "間隔が 3 日に延び、星は下がらない");
            foreach (int i in new[] { 0, 1, 2 }) p.AddTime(60, d.AddDays(i));
            Check(p.Streak(d.AddDays(2)) == 3 && p.Streak(d.AddDays(3)) == 3 && p.Streak(d.AddDays(4)) == 0, "連続日数(当日未練習は途切れない)");
            p.Save();
            var q = Progress.Load(path);
            Check(q.StarsOf(first.Lesson) == 3 && q.Days.Count == 3 && q.Lessons["f-open"].Due == d.AddDays(4), "保存して読み直せる");
            foreach (var l in Curriculum.All) p.Record(l, 0.8, l.Bpm, d);
            Check(p.Next() == null && p.Today(d).Count > 0, "全部合格した後も練習が出る");
            File.WriteAllText(path, "{壊れた");
            Check(Progress.Load(path).Lessons.Count == 0 && File.Exists(path + ".broken"), "壊れた記録は .broken に残す");
        }
        finally { File.Delete(path); File.Delete(path + ".broken"); }
    }
}
