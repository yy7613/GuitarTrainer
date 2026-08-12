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
    };

    static int[] BarreE(int f, string q) => q == "maj"
        ? [f, f + 2, f + 2, f + 1, f, f]
        : [f, f + 2, f + 2, f, f, f];

    static int[] BarreA(int f, string q) => q == "maj"
        ? [-1, f, f + 2, f + 2, f + 2, f]
        : [-1, f, f + 2, f + 2, f + 1, f];

    public static int[] ShapeFor(int rootPc, string quality)
    {
        if (Open.TryGetValue((rootPc, quality), out var s))
            return (int[])s.Clone();
        int fretE = ((rootPc - 4) % 12 + 12) % 12;
        int fretA = ((rootPc - 9) % 12 + 12) % 12;
        if (fretE == 0) fretE = 12;
        if (fretA == 0) fretA = 12;
        return fretA <= fretE ? BarreA(fretA, quality) : BarreE(fretE, quality);
    }

    public static string LabelFor(int rootPc, string quality) =>
        MusicNames.NoteNames[rootPc] + (quality == "min" ? "m" : "");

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
    };

    /// <summary>ShapeFor と同じフォームに対する指番号(6弦→1弦)。</summary>
    public static int[] FingersFor(int rootPc, string quality)
    {
        if (OpenFingers.TryGetValue((rootPc, quality), out var f))
            return (int[])f.Clone();
        int fretE = ((rootPc - 4) % 12 + 12) % 12;
        int fretA = ((rootPc - 9) % 12 + 12) % 12;
        if (fretE == 0) fretE = 12;
        if (fretA == 0) fretA = 12;
        if (fretA <= fretE)   // A フォームバレー
            return quality == "maj" ? [0, 1, 3, 3, 3, 1] : [0, 1, 3, 4, 2, 1];
        return quality == "maj" ? [1, 3, 4, 2, 1, 1] : [1, 3, 4, 1, 1, 1];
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
