using System.Windows;
using System.Windows.Media;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// 指板ビュー。押さえる場所を光らせる(コード=緑、メロディー=橙)。
/// 検出中の音は水色リングで表示。下が6弦(低音E)—— TAB・ハイウェイと同じ向き。
/// </summary>
public sealed class FretboardControl : FrameworkElement
{
    public AnalysisResult? Analysis;
    public double CurrentTime;
    public bool ChordMode;
    public double DetectedMidi;   // <=0 で非表示

    const int FretCount = 16;
    const double Left = 34, Right = 12, Top = 26, Bottom = 20;

    static readonly Pen FretPen = Palette.Pen(Palette.FretWire, 2);
    static readonly Pen MutePen = Palette.Pen(Palette.Ng, 2);
    static readonly Pen NextPen = Palette.Pen(Palette.Warn, 2.5);
    static readonly Pen DetectPen = Palette.Pen(Palette.Cyan, 2.5);

    double FretX(int f, double w) => Left + f / (double)FretCount * (w - Left - Right);
    static double StringY(int s, double top, double bottom) =>
        bottom - s / 5.0 * (bottom - top);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 60 || h < 60) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRoundedRectangle(Palette.Panel, null, new Rect(0, 0, w, h), 10, 10);
        double top = Top, bottom = h - Bottom;

        // 指板・ナット・フレット
        dc.DrawRectangle(Palette.Wood, null,
            new Rect(Left, top - 10, w - Left - Right, bottom - top + 20));
        dc.DrawRectangle(Palette.Nut, null, new Rect(Left - 4, top - 10, 5, bottom - top + 20));
        for (int f = 1; f <= FretCount; f++)
        {
            double x = FretX(f, w);
            dc.DrawLine(FretPen, new Point(x, top - 10), new Point(x, bottom + 10));
        }

        // インレイ・フレット番号
        double midY = (top + bottom) / 2;
        foreach (int f in (int[])[3, 5, 7, 9, 15])
            dc.DrawEllipse(Palette.Inlay, null,
                new Point((FretX(f - 1, w) + FretX(f, w)) / 2, midY), 5, 5);
        foreach (double dy in (double[])[-22, 22])
            dc.DrawEllipse(Palette.Inlay, null,
                new Point((FretX(11, w) + FretX(12, w)) / 2, midY + dy), 5, 5);
        foreach (int f in (int[])[3, 5, 7, 9, 12, 15])
            Palette.DrawTextCentered(dc, f.ToString(), 10, Palette.Dim,
                (FretX(f - 1, w) + FretX(f, w)) / 2, h - 9, ppd);

        // 弦(巻き弦は金色・太め)
        for (int s = 0; s < 6; s++)
        {
            double y = StringY(s, top, bottom);
            var pen = Palette.Pen(s < 3 ? Palette.StringWound : Palette.StringPlain, 2.4 - s * 0.3);
            dc.DrawLine(pen, new Point(Left - 4, y), new Point(w - Right, y));
        }
        var tuning = Analysis?.Tuning ?? ["E2", "A2", "D3", "G3", "B3", "E4"];
        for (int s = 0; s < 6; s++)
            dc.DrawText(Palette.Ft(tuning[s], 11, Palette.Dim, ppd),
                new Point(4, StringY(s, top, bottom) - 8));

        void Dot(int s, int f, Brush? fill, Pen? stroke, string? label, Brush? labelBrush)
        {
            double y = StringY(s, top, bottom);
            double x = f == 0 ? Left - 16 : (FretX(f - 1, w) + FretX(f, w)) / 2;
            dc.DrawEllipse(fill, stroke, new Point(x, y), 11, 11);
            if (!string.IsNullOrEmpty(label))
                Palette.DrawTextCentered(dc, label, 12, labelBrush ?? Palette.NoteText,
                    x, y, ppd, bold: true);
        }
        void Mute(int s)
        {
            double y = StringY(s, top, bottom);
            dc.DrawLine(MutePen, new Point(Left - 22, y - 6), new Point(Left - 10, y + 6));
            dc.DrawLine(MutePen, new Point(Left - 22, y + 6), new Point(Left - 10, y - 6));
        }

        NoteEvent? snapTarget = null;   // 検出ドットの表示先を寄せるターゲット
        if (Analysis is { } a)
        {
            if (ChordMode)
            {
                var cur = a.Chords.FirstOrDefault(c => c.Start <= CurrentTime && CurrentTime < c.End);
                if (cur != null)
                {
                    var fingers = ChordShapes.FingersFor(cur.Root, cur.Quality);
                    for (int s = 0; s < 6; s++)
                    {
                        int f = cur.Frets[s];
                        if (f < 0) Mute(s);
                        else Dot(s, f, Palette.Ok, null,
                            f == 0 || fingers[s] == 0 ? null : ChordShapes.FingerNames[fingers[s]],
                            null);
                    }
                }
            }
            else
            {
                // 直近2ノート(次=橙リング、今=橙塗り)
                NoteEvent? cur = null, next = null;
                foreach (var n in a.Notes)
                {
                    if (n.T + Math.Max(0.35, n.D) < CurrentTime) continue;
                    if (n.T > CurrentTime + 2.5) break;
                    if (cur == null) cur = n;
                    else { next = n; break; }
                }
                if (next != null)
                    Dot(next.StringIndex, next.Fret, null, NextPen,
                        next.Fret.ToString(), Palette.Warn);
                if (cur != null)
                {
                    Dot(cur.StringIndex, cur.Fret, Palette.Warn, null,
                        cur.Fret.ToString(), null);
                    snapTarget = cur;
                }
            }
        }

        // 検出音(水色リング)。同じ音は複数の弦で出せて弦までは特定できないため、
        // ターゲットと音名が一致すればターゲットの弦に、そうでなければ
        // ターゲットに近いポジション(無ければ最低フレット)に表示する
        if (DetectedMidi > 0)
        {
            int m = (int)Math.Round(DetectedMidi);
            if (snapTarget != null && ((m - snapTarget.Midi) % 12 + 12) % 12 == 0)
            {
                Dot(snapTarget.StringIndex, snapTarget.Fret, null, DetectPen, null, null);
            }
            else
            {
                int bestS = -1, bestF = 0;
                double bestCost = double.MaxValue;
                for (int s = 0; s < 6; s++)
                {
                    int f = m - MusicNames.OpenStrings[s];
                    if (f < 0 || f > FretCount) continue;
                    double cost = snapTarget != null
                        ? Math.Abs(f - snapTarget.Fret) + 2.0 * Math.Abs(s - snapTarget.StringIndex)
                        : f;
                    if (cost < bestCost) { bestCost = cost; bestS = s; bestF = f; }
                }
                if (bestS >= 0)
                    Dot(bestS, bestF, null, DetectPen, null, null);
            }
        }
    }
}
