using System.Windows;
using System.Windows.Media;
using GuitarTrainer.App.Game;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// TAB 譜ハイウェイ。ノートが右から左へ流れ、判定線(左)を通過するタイミングで弾く。
/// 上部はコード帯。下が6弦(低音E)、上が1弦 —— TAB 譜と同じ向き。
/// </summary>
public sealed class HighwayControl : FrameworkElement
{
    public AnalysisResult? Analysis;
    public GameSession? Session;
    public double CurrentTime;
    public double PxPerSec = 160;
    public bool ChordMode;

    const double HitX = 110;
    const double BandH = 24;

    static readonly LinearGradientBrush HitLineBrush;
    static readonly Pen ActivePen = Palette.Pen(Palette.Warn, 2);
    static readonly Pen BeatPen = Palette.Pen(Palette.BeatLine, 1);
    static readonly Pen BarPen = Palette.Pen(Palette.BarLine, 1);

    static HighwayControl()
    {
        HitLineBrush = new LinearGradientBrush(
            [new GradientStop(Color.FromArgb(0, 0x4D, 0xA3, 0xFF), 0),
             new GradientStop(Color.FromArgb(0xE6, 0x4D, 0xA3, 0xFF), 0.5),
             new GradientStop(Color.FromArgb(0, 0x4D, 0xA3, 0xFF), 1)],
            new Point(0, 0.5), new Point(1, 0.5));
        HitLineBrush.Freeze();
    }

    static double StringY(int s, double top, double bottom) =>
        bottom - s / 5.0 * (bottom - top);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRoundedRectangle(Palette.Panel, null, new Rect(0, 0, w, h), 10, 10);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 10, 10));

        double top = BandH + 22, bottom = h - 16;
        double t = CurrentTime;
        double tMin = t - HitX / PxPerSec - 1;
        double tMax = t + (w - HitX) / PxPerSec + 1;
        double T2X(double tt) => HitX + (tt - t) * PxPerSec;

        // 弦(TAB 6線)+ 弦名
        var tuning = Analysis?.Tuning ?? ["E2", "A2", "D3", "G3", "B3", "E4"];
        for (int s = 0; s < 6; s++)
        {
            double y = StringY(s, top, bottom);
            dc.DrawLine(Palette.Pen(Palette.Line, s < 2 ? 1.6 : 1), new Point(0, y), new Point(w, y));
            dc.DrawText(Palette.Ft(tuning[s], 11, Palette.Dim, ppd), new Point(6, y - 16));
        }

        if (Analysis is { } a)
        {
            // 拍・小節線
            foreach (var bt in a.Beats)
            {
                if (bt < tMin || bt > tMax) continue;
                double x = T2X(bt);
                dc.DrawLine(BeatPen, new Point(x, top - 8), new Point(x, bottom + 8));
            }
            foreach (var bt in a.Bars)
            {
                if (bt < tMin || bt > tMax) continue;
                double x = T2X(bt);
                dc.DrawLine(BarPen, new Point(x, top - 12), new Point(x, bottom + 10));
            }

            // コード帯
            for (int i = 0; i < a.Chords.Count; i++)
            {
                var c = a.Chords[i];
                if (c.End < tMin || c.Start > tMax) continue;
                double x1 = Math.Max(-40, T2X(c.Start));
                double x2 = Math.Min(w + 40, T2X(c.End));
                bool active = c.Start <= t && t < c.End;
                Brush fill = Palette.ChordBand;
                if (Session != null && Session.ChordStats[i].Done)
                    fill = Session.ChordStats[i].Hit ? Palette.ChordBandHit : Palette.ChordBandMiss;
                else if (active)
                    fill = Palette.ChordBandActive;
                dc.DrawRectangle(fill, null, new Rect(x1, 2, Math.Max(0, x2 - x1 - 2), BandH));
                dc.DrawText(
                    Palette.Ft(c.Label, active ? 14 : 12, active ? Palette.Text : Palette.Dim,
                               ppd, active),
                    new Point(x1 + 6, active ? 4 : 6));

                // コード練習: 一致ゲージ
                if (ChordMode && Session != null && active)
                {
                    var st = Session.ChordStats[i];
                    if (!st.Done && st.Total > 0)
                    {
                        double ratio = Math.Min(1.0, (double)st.Matched / st.Total);
                        dc.DrawRectangle(Palette.Ok, null,
                            new Rect(x1, BandH, Math.Max(0, (x2 - x1 - 2) * ratio), 3));
                    }
                }
            }

            // ノート(TAB)
            for (int i = 0; i < a.Notes.Count; i++)
            {
                var n = a.Notes[i];
                if (n.T + n.D < tMin || n.T > tMax) continue;
                double x = T2X(n.T);
                double nw = Math.Max(26, n.D * PxPerSec - 4);
                double y = StringY(n.StringIndex, top, bottom);
                var st = Session?.NoteStates[i] ?? NoteStatus.Pending;
                bool active = n.T - 0.05 <= t && t <= n.T + Math.Max(0.35, n.D);

                Brush fill = Palette.NoteFill;
                Brush txt = Palette.NoteText;
                if (st == NoteStatus.Hit) fill = Palette.Ok;
                else if (st == NoteStatus.Miss) { fill = Palette.Ng; txt = Palette.Text; }
                else if (x + nw < HitX) fill = Palette.NotePast;

                dc.DrawRoundedRectangle(fill,
                    active && st == NoteStatus.Pending ? ActivePen : null,
                    new Rect(x, y - 10, nw, 20), 6, 6);
                Palette.DrawTextCentered(dc, n.Fret.ToString(), 13, txt,
                    x + Math.Min(nw / 2, 14), y, ppd, bold: true);

                // 判定直後のフローティング表示(PERFECT / GOOD / MISS)
                if (Session != null && st != NoteStatus.Pending)
                {
                    double age = t - Session.JudgedAt[i];
                    if (age >= 0 && age < 0.8)
                    {
                        (string gtxt, Brush gb) = st == NoteStatus.Miss
                            ? ("MISS", (Brush)Palette.Ng)
                            : Session.Grades[i] == NoteGrade.Perfect
                                ? ("PERFECT", Palette.Accent)
                                : ("GOOD", Palette.Ok);
                        Palette.DrawTextCentered(dc, gtxt, 11, gb,
                            x + Math.Min(nw / 2, 14), y - 22 - age * 14, ppd, bold: true);
                    }
                }
            }
        }
        else
        {
            Palette.DrawTextCentered(dc, "曲を解析すると、ここに TAB 譜が流れます",
                13, Palette.Dim, w / 2, h / 2, ppd);
        }

        // 判定線
        dc.DrawRectangle(HitLineBrush, null, new Rect(HitX - 10, top - 16, 20, bottom - top + 32));
        dc.Pop();
    }
}
