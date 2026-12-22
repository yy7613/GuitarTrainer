namespace GuitarTrainer.Core.Analysis;

/// <summary>
/// ギターのコードフォーム辞書。
/// フォームは6弦→1弦のフレット番号 6 要素。-1 はミュート、0 は開放。
/// オープンコードを優先し、無いルートは E/A フォームのバレーで低い方を選ぶ。
/// </summary>
public static class ChordShapes
{
    static readonly Dictionary<(int Root, string Quality), int[]> Open = new()
    {
        [(0, "maj")] = [-1, 3, 2, 0, 1, 0],    // C
        [(9, "maj")] = [-1, 0, 2, 2, 2, 0],    // A
        [(7, "maj")] = [3, 2, 0, 0, 0, 3],     // G
        [(4, "maj")] = [0, 2, 2, 1, 0, 0],     // E
        [(2, "maj")] = [-1, -1, 0, 2, 3, 2],   // D
        [(9, "min")] = [-1, 0, 2, 2, 1, 0],    // Am
        [(4, "min")] = [0, 2, 2, 0, 0, 0],     // Em
        [(2, "min")] = [-1, -1, 0, 2, 3, 1],   // Dm
        [(4, "7")] = [0, 2, 0, 1, 0, 0],       // E7
        [(4, "5")] = [0, 2, 2, -1, -1, -1],    // E5
        [(9, "5")] = [-1, 0, 2, 2, -1, -1],    // A5
        [(2, "5")] = [-1, -1, 0, 2, 3, -1],    // D5
        [(9, "7")] = [-1, 0, 2, 0, 2, 0],      // A7
        [(2, "7")] = [-1, -1, 0, 2, 1, 2],     // D7
        [(7, "7")] = [3, 2, 0, 0, 0, 1],       // G7
        [(9, "m7")] = [-1, 0, 2, 0, 1, 0],     // Am7
        [(4, "m7")] = [0, 2, 0, 0, 0, 0],      // Em7
        [(2, "m7")] = [-1, -1, 0, 2, 1, 1],    // Dm7
        [(0, "maj7")] = [-1, 3, 2, 0, 0, 0],   // Cmaj7
    };

    /// <summary>移動できるフォーム。6弦ルート(E 型)と 5弦ルート(A 型)、値はルートのフレットからの差。</summary>
    static readonly Dictionary<string, (int[] E, int[] EFingers, int[] A, int[] AFingers)> Movable = new()
    {
        ["maj"] = ([0, 2, 2, 1, 0, 0], [1, 3, 4, 2, 1, 1], [X, 0, 2, 2, 2, 0], [0, 1, 3, 3, 3, 1]),
        ["min"] = ([0, 2, 2, 0, 0, 0], [1, 3, 4, 1, 1, 1], [X, 0, 2, 2, 1, 0], [0, 1, 3, 4, 2, 1]),
        ["7"] = ([0, 2, 0, 1, 0, 0], [1, 3, 1, 2, 1, 1], [X, 0, 2, 0, 2, 0], [0, 1, 3, 1, 4, 1]),
        ["m7"] = ([0, 2, 0, 0, 0, 0], [1, 3, 1, 1, 1, 1], [X, 0, 2, 0, 1, 0], [0, 1, 3, 1, 2, 1]),
        ["maj7"] = ([0, X, 1, 1, 0, X], [1, 0, 3, 4, 2, 0], [X, 0, 2, 1, 2, 0], [0, 1, 3, 2, 4, 1]),
        ["m7b5"] = ([0, X, 0, 0, -1, X], [2, 0, 3, 4, 1, 0], [X, 0, 1, 0, 1, X], [0, 1, 3, 2, 4, 0]),
        ["5"] = ([0, 2, 2, X, X, X], [1, 3, 4, 0, 0, 0], [X, 0, 2, 2, X, X], [0, 1, 3, 4, 0, 0]),
    };
    public static IEnumerable<string> Qualities => Movable.Keys;
    const int X = -99;   // ミュート

    public static bool IsMinor(string quality) => quality is "min" or "m7" or "m7b5";
    public static string Suffix(string quality) => quality switch { "maj" => "", "min" => "m", _ => quality };

    /// <summary>構成音(ルートからの半音)。</summary>
    public static int[] Tones(string quality) => quality switch
    {
        "min" => [0, 3, 7],
        "7" => [0, 4, 7, 10],
        "m7" => [0, 3, 7, 10],
        "maj7" => [0, 4, 7, 11],
        "m7b5" => [0, 3, 6, 10],
        "5" => [0, 7],
        _ => [0, 4, 7],
    };

    static (bool AForm, int Fret) MovableAt(int rootPc)
    {
        int fretE = ((rootPc - 4) % 12 + 12) % 12;
        int fretA = ((rootPc - 9) % 12 + 12) % 12;
        if (fretE == 0) fretE = 12;
        if (fretA == 0) fretA = 12;
        return fretA <= fretE ? (true, fretA) : (false, fretE);
    }

    public static int[] ShapeFor(int rootPc, string quality)
    {
        if (Open.TryGetValue((rootPc, quality), out var s))
            return (int[])s.Clone();
        var (aForm, fret) = MovableAt(rootPc);
        var m = Movable[quality];
        return [.. (aForm ? m.A : m.E).Select(d => d == X ? -1 : fret + d)];
    }

    public static string LabelFor(int rootPc, string quality) =>
        MusicNames.NoteNames[rootPc] + Suffix(quality);

    // ---- 運指(どの指で押さえるか)。0=なし(開放/ミュート)、1=人差し指…4=小指

    public static readonly string[] FingerNames = ["", "人", "中", "薬", "小"];

    static readonly Dictionary<(int Root, string Quality), int[]> OpenFingers = new()
    {
        [(0, "maj")] = [0, 3, 2, 0, 1, 0],   // C
        [(9, "maj")] = [0, 0, 1, 2, 3, 0],   // A
        [(7, "maj")] = [2, 1, 0, 0, 0, 3],   // G
        [(4, "maj")] = [0, 2, 3, 1, 0, 0],   // E
        [(2, "maj")] = [0, 0, 0, 1, 3, 2],   // D
        [(9, "min")] = [0, 0, 2, 3, 1, 0],   // Am
        [(4, "min")] = [0, 2, 3, 0, 0, 0],   // Em
        [(2, "min")] = [0, 0, 0, 2, 3, 1],   // Dm
        [(4, "7")] = [0, 2, 0, 1, 0, 0],     // E7
        [(4, "5")] = [0, 1, 1, 0, 0, 0],     // E5(人差し指 1 本で 2 弦)
        [(9, "5")] = [0, 0, 1, 1, 0, 0],     // A5
        [(2, "5")] = [0, 0, 0, 1, 2, 0],     // D5
        [(9, "7")] = [0, 0, 2, 0, 3, 0],     // A7
        [(2, "7")] = [0, 0, 0, 2, 1, 3],     // D7
        [(7, "7")] = [3, 2, 0, 0, 0, 1],     // G7
        [(9, "m7")] = [0, 0, 2, 0, 1, 0],    // Am7
        [(4, "m7")] = [0, 2, 0, 0, 0, 0],    // Em7
        [(2, "m7")] = [0, 0, 0, 2, 1, 1],    // Dm7
        [(0, "maj7")] = [0, 3, 2, 0, 0, 0],  // Cmaj7
    };

    /// <summary>ShapeFor と同じフォームに対する指番号(6弦→1弦)。</summary>
    public static int[] FingersFor(int rootPc, string quality)
    {
        if (OpenFingers.TryGetValue((rootPc, quality), out var f))
            return (int[])f.Clone();
        var (aForm, _) = MovableAt(rootPc);
        var frets = ShapeFor(rootPc, quality);   // 1f 付近では形の一部が開放弦になり、指が要らない
        return [.. (aForm ? Movable[quality].AFingers : Movable[quality].EFingers).Select((f, i) => frets[i] > 0 ? f : 0)];
    }

    /// <summary>
    /// フォームと指番号が、4 フレット以内・4 本の指以内で無理なくまとまるかを確認する。
    /// 同じ指を複数弦に使う場合は同一フレットのバレーだけを許す。
    /// </summary>
    public static bool IsNaturalShape(int[] frets, int[] fingers)
    {
        if (frets.Length != 6 || fingers.Length != 6) return false;

        var pressed = frets.Where(f => f > 0).ToArray();
        if (pressed.Any(f => f > MusicNames.MaxFret)) return false;
        if (frets.Any(f => f < -1)) return false;
        if (pressed.Length > 0 && pressed.Max() - pressed.Min() > 3) return false;
        if (frets.Any(f => f == 0) && pressed.Any(f => f > 4)) return false;

        for (int s = 0; s < 6; s++)
        {
            if (frets[s] <= 0 && fingers[s] != 0) return false;
            if (frets[s] > 0 && fingers[s] is < 1 or > 4) return false;
        }

        foreach (var group in Enumerable.Range(0, 6)
                     .Where(s => fingers[s] > 0)
                     .GroupBy(s => fingers[s]))
        {
            if (group.Select(s => frets[s]).Distinct().Count() > 1) return false;
        }

        return true;
    }
}
