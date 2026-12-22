using System.Text.Json;

namespace GuitarTrainer.Core.Learning;

public sealed class LessonRecord
{
    public int Stars { get; set; }
    public double BestAccuracy { get; set; }
    public int BestBpm { get; set; }       // 合格した最高 BPM
    public int Plays { get; set; }
    public DateOnly Last { get; set; }
    /// <summary>復習の段階。合格のたびに間隔が延びる。</summary>
    public int ReviewStep { get; set; }
    public DateOnly Due { get; set; }
}

public sealed record PlanItem(string Label, Lesson Lesson, string Why);

/// <summary>
/// 学習の記録(progress.json)。合格したレッスンは 1→3→7→14→30 日後に復習へ出し、
/// 「今日の練習」を、準備運動+復習+新しい 1 つで組み立てる。
/// </summary>
public sealed class Progress
{
    public const double PassAccuracy = 0.70;
    static readonly int[] ReviewDays = [1, 3, 7, 14, 30];

    public string Goal { get; set; } = "rock";
    public Dictionary<string, LessonRecord> Lessons { get; set; } = [];
    /// <summary>日付 → 練習した秒数。</summary>
    public SortedDictionary<DateOnly, int> Days { get; set; } = [];

    static string DefaultPath => Path.Combine(ProjectPaths.Root, "progress.json");
    string _path = DefaultPath;

    public static bool Exists => File.Exists(DefaultPath);

    public static Progress Load(string? path = null)
    {
        path ??= DefaultPath;
        Progress? p = null;
        if (File.Exists(path))
        {
            try { p = JsonSerializer.Deserialize<Progress>(File.ReadAllText(path)); }
            catch (JsonException)
            {
                // 読めない記録を空で上書きしてしまわないように残しておく
                try { File.Copy(path, path + ".broken", overwrite: true); } catch (IOException) { }
            }
        }
        p ??= new Progress();
        p._path = path;
        return p;
    }

    /// <summary>途中で落ちても壊れないよう、別ファイルに書いてから差し替える。</summary>
    public void Save()
    {
        string tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _path, overwrite: true);
    }

    public int StarsOf(Lesson l) => Lessons.TryGetValue(l.Id, out var r) ? r.Stars : 0;
    public bool Passed(Lesson l) => StarsOf(l) > 0;

    public static int StarsFor(double accuracy) =>
        accuracy >= 0.95 ? 3 : accuracy >= 0.85 ? 2 : accuracy >= PassAccuracy ? 1 : 0;

    /// <summary>結果を記録し、今回の星を返す。教材の BPM より遅い演奏は星 2 まで。</summary>
    public int Record(Lesson l, double accuracy, int bpm, DateOnly today)
    {
        int stars = StarsFor(accuracy);
        if (bpm < l.Bpm) stars = Math.Min(stars, 2);
        if (!Lessons.TryGetValue(l.Id, out var r)) Lessons[l.Id] = r = new LessonRecord();
        r.Plays++;
        r.Last = today;
        r.BestAccuracy = Math.Max(r.BestAccuracy, accuracy);
        r.Stars = Math.Max(r.Stars, stars);
        if (stars > 0)
        {
            r.BestBpm = Math.Max(r.BestBpm, bpm);
            // 同じ日に何度合格しても、間隔は 1 段しか延ばさない
            if (r.Due <= today)
            {
                r.Due = today.AddDays(ReviewDays[Math.Min(r.ReviewStep, ReviewDays.Length - 1)]);
                r.ReviewStep++;
            }
        }
        else if (r.Stars > 0)
        {
            r.ReviewStep = 0;      // 忘れていたら、また短い間隔から
            r.Due = today.AddDays(1);
        }
        return stars;
    }

    public void AddTime(double seconds, DateOnly today)
    {
        if (seconds >= 1) Days[today] = Days.GetValueOrDefault(today) + (int)seconds;
    }

    /// <summary>連続日数。今日まだ弾いていなくても、昨日まで続いていれば途切れない。</summary>
    public int Streak(DateOnly today)
    {
        var d = Days.ContainsKey(today) ? today : today.AddDays(-1);
        int n = 0;
        while (Days.ContainsKey(d)) { n++; d = d.AddDays(-1); }
        return n;
    }

    /// <summary>次に勧める BPM。合格した速さから 10 ずつ、目標まで。</summary>
    public int SuggestBpm(Lesson l) =>
        Lessons.TryGetValue(l.Id, out var r) && r.BestBpm > 0 ? Math.Clamp(r.BestBpm + 10, l.Bpm, Math.Max(l.Bpm, l.GoalBpm)) : l.Bpm;

    public Lesson? Next() => Curriculum.Path(Goal).FirstOrDefault(l => !Passed(l));

    public List<PlanItem> Today(DateOnly today)
    {
        var plan = new List<PlanItem>();
        // 準備運動: 合格済みの指の練習から、いちばん長く弾いていないもの
        var warm = Curriculum.Tracks[0].Lessons.Where(l => l.Id is "f-1234" or "f-back" or "f-spider" or "f-shift")
            .Where(Passed).OrderBy(l => Lessons[l.Id].Last).FirstOrDefault();
        if (warm != null) plan.Add(new("準備運動", warm, "指をほぐす"));

        foreach (var l in Curriculum.All.Where(l => Passed(l) && l != warm && Lessons[l.Id].Due <= today)
                     .OrderBy(l => Lessons[l.Id].Due).Take(2))
            plan.Add(new("復習", l, $"前回から {today.DayNumber - Lessons[l.Id].Last.DayNumber} 日"));

        if (Next() is { } next)
            plan.Add(new(Lessons.ContainsKey(next.Id) ? "つづき" : "新しい", next, Curriculum.TrackOf(next).Title));

        // 全部合格したら、星 3 でないものを磨く
        if (plan.Count == 0 || Next() == null)
            foreach (var l in Curriculum.All.Where(l => StarsOf(l) < 3 && plan.All(p => p.Lesson != l)).Take(2))
                plan.Add(new("磨く", l, "★3 をめざす"));
        return plan;
    }
}
