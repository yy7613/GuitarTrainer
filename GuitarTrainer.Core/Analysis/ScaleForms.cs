namespace GuitarTrainer.Core.Analysis;

/// <summary>スケールを弾く場所。ギタリストの覚え方(何弦にルートを置くか)に合わせる。</summary>
public enum FretForm
{
    /// <summary>開放弦を含む 0〜4 フレット付近。</summary>
    Low,
    /// <summary>6弦にルート。2 オクターブ。</summary>
    Root6,
    /// <summary>5弦にルート。1 オクターブ半。</summary>
    Root5,
    /// <summary>12 フレット以上のハイポジション。</summary>
    High,
}

public enum ScalePattern { UpDown, Thirds, Fours, Random }

/// <summary>任意のキー・スケール・場所から、弾ける運指つきの音列を作る。</summary>
public static class ScaleForms
{
    public static string Name(FretForm f) => f switch
    {
        FretForm.Low => "ロー(開放弦あり)",
        FretForm.Root6 => "6弦ルート",
        FretForm.Root5 => "5弦ルート",
        _ => "ハイ(12f〜)",
    };

    public static string Name(ScalePattern p) => p switch
    {
        ScalePattern.UpDown => "上がって下がる",
        ScalePattern.Thirds => "3度とび",
        ScalePattern.Fours => "4音ずつ",
        _ => "ランダム",
    };

    /// <summary>ルートを置く弦とフレット。</summary>
    public static (int String, int Fret) RootAt(int tonic, FretForm form)
    {
        int Fret(int s) => MusicKey.Mod12(tonic - MusicNames.OpenStrings[s]);
        switch (form)
        {
            case FretForm.Low:
                // 0〜3f で取れる最も低いルート(6弦 → 5弦 → 4弦)
                for (int s = 0; s < 3; s++) if (Fret(s) <= 3) return (s, Fret(s));
                // C# と G# だけは 4f
                return Fret(0) == 4 ? (0, 4) : (1, 4);
            case FretForm.Root6:
                return (0, Fret(0) == 0 ? 12 : Fret(0));
            case FretForm.Root5:
                return (1, Fret(1) == 0 ? 12 : Fret(1));
            default:
                for (int s = 0; s < 3; s++) if (Fret(s) <= 4) return (s, Fret(s) + 12);
                return (0, Fret(0) + 12);
        }
    }

    /// <summary>その場所で弾けるスケールの音(低い順)。</summary>
    public static int[] Run(int tonic, ScaleDef scale, FretForm form)
    {
        var (s, fret) = RootAt(tonic, form);
        int root = MusicNames.OpenStrings[s] + fret;
        int top = Math.Min(root + 24, MusicNames.OpenStrings[5] + (form == FretForm.Low ? Math.Max(3, fret) : fret + 3));
        top = Math.Min(top, MusicNames.GuitarHigh);
        return [.. Enumerable.Range(root, top - root + 1).Where(m => scale.Contains(tonic, m))];
    }

    public static int[] Order(int[] run, ScalePattern pattern, Random rng)
    {
        int n = run.Length;
        IEnumerable<int> idx = pattern switch
        {
            ScalePattern.Thirds =>
                Enumerable.Range(0, n - 2).SelectMany(i => new[] { i, i + 2 })
                    .Concat(Enumerable.Range(0, n - 2).SelectMany(i => new[] { n - 1 - i, n - 3 - i })),
            ScalePattern.Fours =>
                Enumerable.Range(0, n - 3).SelectMany(i => Enumerable.Range(i, 4))
                    .Concat(Enumerable.Range(0, n - 3).SelectMany(i => Enumerable.Range(0, 4).Select(k => n - 1 - i - k))),
            ScalePattern.Random => RandomWalk(n, 32, rng),
            _ => Enumerable.Range(0, n).Concat(Enumerable.Range(0, n - 1).Reverse()),
        };
        return [.. idx.Select(i => run[i])];
    }

    static IEnumerable<int> RandomWalk(int n, int count, Random rng)
    {
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            yield return at;
            int next;
            do next = Math.Clamp(at + rng.Next(-4, 5), 0, n - 1); while (next == at);
            at = next;
        }
        yield return 0;   // ルートで終わる
    }

    /// <summary>この場所の形で弾く運指を割り当てる。</summary>
    public static void AssignFingering(List<NoteEvent> notes, int tonic, FretForm form)
    {
        var (_, fret) = RootAt(tonic, form);
        FretboardMapper.Assign(notes, new FingeringHint
        {
            PreferHand = form == FretForm.Low ? 1 : Math.Clamp(fret, 1, FretboardMapper.MaxHand),
            AvoidOpen = form != FretForm.Low,
        });
    }
}
