using System.Text;

namespace GuitarTrainer.Core.Analysis;

/// <summary>
/// 解析結果をテキストの TAB 譜にする。検出した拍に合わせて 16 分音符の升目へ置き、
/// 小節線・コード・ポジションを添える。印刷や他のアプリへの貼り付け用。
/// </summary>
public static class TabWriter
{
    const int PerBeat = 4;
    const int BeatsPerBar = 4;
    const int BarsPerLine = 2;
    const int Cell = 3;
    static readonly string[] Names = ["e", "B", "G", "D", "A", "E"];   // 上=1弦

    public static string Write(AnalysisResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine(r.File);
        sb.AppendLine($"テンポ {r.Tempo} BPM / 調 {KeyText(r)} / 標準チューニング" +
                      (Math.Abs(r.TuningCents) >= 10 ? $"(音源は {r.TuningCents:+0;-0} セントずれ)" : ""));
        sb.AppendLine("pos 行の数字は人差し指を置くフレット。自動採譜なので、耳で確かめながら使ってください。");
        sb.AppendLine();

        const int slotsPerBar = PerBeat * BeatsPerBar;
        var grid = BuildGrid(r);
        int SlotOf(double t) => (int)Math.Round(BeatPosition(grid, t) * PerBeat);

        // ノートを升目へ。同じ升に 2 音入るときは後ろの空きへ 1 つだけずらす
        var slots = new SortedDictionary<int, NoteEvent>();
        int dropped = 0;
        foreach (var n in r.Notes)
        {
            int s = Math.Max(0, SlotOf(n.T));
            if (slots.ContainsKey(s)) s++;
            if (!slots.TryAdd(s, n)) dropped++;
        }
        var chordAt = new SortedDictionary<int, string>();
        foreach (var c in r.Chords) chordAt[Math.Max(0, SlotOf(c.Start))] = c.Label;

        int last = Math.Max(slots.Count > 0 ? slots.Keys.Max() : 0, chordAt.Count > 0 ? chordAt.Keys.Max() : 0);
        int bars = last / slotsPerBar + 1;
        int prevHand = -1;
        for (int bar = 0; bar < bars; bar += BarsPerLine)
        {
            int end = Math.Min(bars, bar + BarsPerLine);
            var chord = new StringBuilder("    ");
            var pos = new StringBuilder("pos ");
            var lines = Names.Select(n => new StringBuilder($"{n} |-")).ToArray();
            for (int b = bar; b < end; b++)
            {
                for (int i = 0; i < slotsPerBar; i++)
                {
                    int slot = b * slotsPerBar + i;
                    int col = 4 + (b - bar) * (slotsPerBar * Cell + 2) + i * Cell;
                    if (chordAt.TryGetValue(slot, out var label)) Put(chord, col, label);
                    slots.TryGetValue(slot, out var n);
                    if (n != null && n.Hand != prevHand) { Put(pos, col, n.Hand.ToString()); prevHand = n.Hand; }
                    for (int s = 0; s < 6; s++)
                        lines[5 - s].Append(n?.StringIndex == s ? n.Fret.ToString().PadRight(Cell, '-') : new string('-', Cell));
                }
                foreach (var l in lines) l.Append(b == end - 1 ? "|" : "|-");
            }
            sb.AppendLine($"[{bar + 1}小節 {TimeSpan.FromSeconds(Math.Max(0, TimeAt(grid, bar * BeatsPerBar))):m\\:ss}]");
            sb.AppendLine(chord.ToString().TrimEnd());
            sb.AppendLine(pos.ToString().TrimEnd());
            foreach (var l in lines) sb.AppendLine(l.ToString());
            sb.AppendLine();
        }
        if (dropped > 0) sb.AppendLine($"※ 16 分より細かい {dropped} 音は省略しました。");
        return sb.ToString();
    }

    public static string KeyText(AnalysisResult r)
    {
        if (r.Keys.Count == 0) return "不明";
        return string.Join(" → ", r.Keys.Select((k, i) =>
            i == 0 ? k.Key.Label : $"{k.Key.Label}({TimeSpan.FromSeconds(k.Start):m\\:ss}〜)"));
    }

    static void Put(StringBuilder sb, int col, string text)
    {
        if (sb.Length >= col && sb.Length > 4) sb.Append(' ');   // 前の文字とくっつかないように
        else sb.Append(' ', Math.Max(0, col - sb.Length));
        sb.Append(text);
    }

    /// <summary>拍の時刻。最初の小節頭が 0 拍目。前後は平均間隔で補う。</summary>
    static double[] BuildGrid(AnalysisResult r)
    {
        double beat = r.Tempo > 0 ? 60 / r.Tempo : 0.5;
        var b = r.Beats.ToList();
        if (b.Count == 0) b.Add(0);
        // 先頭が小節の頭に来るよう、曲頭まで 1 小節単位で遡る
        while (b[0] > beat * 0.5)
            for (int i = 0; i < BeatsPerBar; i++) b.Insert(0, b[0] - beat);
        while (b[^1] < r.Duration) b.Add(b[^1] + beat);
        return [.. b];
    }

    static double BeatPosition(double[] grid, double t)
    {
        int i = Array.BinarySearch(grid, t);
        if (i >= 0) return i;
        i = Math.Clamp(~i - 1, 0, Math.Max(0, grid.Length - 2));
        if (grid.Length < 2) return 0;
        return i + (t - grid[i]) / Math.Max(1e-3, grid[i + 1] - grid[i]);
    }

    static double TimeAt(double[] grid, int beat) => grid[Math.Clamp(beat, 0, grid.Length - 1)];
}
