using System.Windows;
using System.Windows.Media;
using GuitarTrainer.Core.Game;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// TAB 譜ハイウェイ。ノートが右から左へ流れ、判定線(左)を通過するタイミングで弾く。
/// 上からコード帯、ポジション帯(人差し指〜小指の 4 フレット)、TAB 6 線。
/// 下が6弦(低音E)、上が1弦 —— TAB 譜と同じ向き。
/// </summary>
public sealed class HighwayControl : FrameworkElement
{
    public AnalysisResult? Analysis;
    public GameSession? Session;
    public double CurrentTime;
    public double PxPerSec = 160;
    public bool ChordMode;

    const double HitX = 110;
    const double BandH = 24;     // コード帯
    const double PosY = 28;      // ポジション帯
    const double PosH = 16;

    static readonly LinearGradientBrush HitLineBrush;
    static readonly Pen ActivePen = Palette.Pen(Palette.Warn, 2);
    static readonly Pen BeatPen = Palette.Pen(Palette.BeatLine, 1);
    static readonly Pen BarPen = Palette.Pen(Palette.BarLine, 1);

    // ポジション区間は譜面が変わったときだけ計算し直す
    AnalysisResult? _segSrc;
    List<PositionSegment> _segs = [];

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

    static double NoteWidth(NoteEvent n, double pxPerSec) =>
        Math.Max(26, n.D * pxPerSec - 4);

    static readonly Pen TiePen = Palette.Pen(Palette.Warn, 1.6);
    static readonly Pen PickPen = Palette.Pen(Palette.Text, 1.5);

    /// <summary>奏法の短い印。画面の説明(レッスンの Steps)と同じ記号を使う。</summary>
    static string? TechLabel(NoteEvent n) => n.Technique switch
    {
        Technique.Hammer => "H",
        Technique.Pull => "P",
        Technique.Slide => "S",
        Technique.Tap => "T",
        Technique.PalmMute => "PM",
        Technique.Harmonic => "◇",
        Technique.Vibrato => "〜ビブラート",
        Technique.Bend => n.Bend == 1 ? "↑半音" : "↑全音",
        _ => null,
    };

    static void DrawTie(DrawingContext dc, double x1, double x2, double y)
    {
        if (x2 - x1 is < 8 or > 400) return;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x1, y), false, false);
            c.QuadraticBezierTo(new Point((x1 + x2) / 2, y - 12), new Point(x2, y), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, TiePen, g);
    }

    static void DrawStroke(DrawingContext dc, NoteEvent n, Point c, double half, Brush brush)
    {
        var pen = Palette.Pen(brush, 2.4);
        if (n.Technique == Technique.Brush)
        {
            dc.DrawLine(pen, new Point(c.X - 6, c.Y - 6), new Point(c.X + 6, c.Y + 6));
            dc.DrawLine(pen, new Point(c.X - 6, c.Y + 6), new Point(c.X + 6, c.Y - 6));
            return;
        }
        // 画面は上が 1弦。ダウン(6弦→1弦)は下から上へ向かう矢印になる
        double tip = n.PickUp ? c.Y + half : c.Y - half, dir = n.PickUp ? -1 : 1;
        dc.DrawLine(pen, new Point(c.X, c.Y - half), new Point(c.X, c.Y + half));
        dc.DrawLine(pen, new Point(c.X, tip), new Point(c.X - 6, tip + dir * 8));
        dc.DrawLine(pen, new Point(c.X, tip), new Point(c.X + 6, tip + dir * 8));
    }

    /// <summary>ピッキングの向き。ダウン=⊓、アップ=∨。</summary>
    static void DrawPick(DrawingContext dc, Point c, bool up)
    {
        if (up)
        {
            dc.DrawLine(PickPen, new Point(c.X - 4, c.Y - 4), new Point(c.X, c.Y + 4));
            dc.DrawLine(PickPen, new Point(c.X, c.Y + 4), new Point(c.X + 4, c.Y - 4));
            return;
        }
        dc.DrawLine(PickPen, new Point(c.X - 4, c.Y + 4), new Point(c.X - 4, c.Y - 3));
        dc.DrawLine(PickPen, new Point(c.X - 4, c.Y - 3), new Point(c.X + 4, c.Y - 3));
        dc.DrawLine(PickPen, new Point(c.X + 4, c.Y - 3), new Point(c.X + 4, c.Y + 4));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRoundedRectangle(Palette.Panel, null, new Rect(0, 0, w, h), 10, 10);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 10, 10));

        double top = PosY + PosH + 20, bottom = h - 16;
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

            // ポジション帯: 同じポジション(人差し指のフレット)が続く区間を 1 本の帯にし、
            // 「5–8f」= 人差し指 5f・小指 8f と表示。帯の切れ目がポジション移動。
            if (!ReferenceEquals(_segSrc, a))
            {
                _segSrc = a;
                // 場所を持たない譜面(ストローク)と音名クイズでは出さない
                _segs = a.Quiz || (a.Notes.Count > 0 && a.Notes[0].TimingOnly) ? [] : FretboardMapper.Segments(a.Notes);
            }
            for (int i = 0; i < _segs.Count; i++)
            {
                var seg = _segs[i];
                double holdEnd = i + 1 < _segs.Count ? _segs[i + 1].Start : double.MaxValue;
                if (holdEnd < tMin || seg.Start > tMax) continue;
                var last = a.Notes[seg.Last];
                double x1 = T2X(seg.Start);
                double x2 = T2X(last.T) + NoteWidth(last, PxPerSec);
                bool active = seg.Start - 0.05 <= t && t < holdEnd;
                dc.DrawRoundedRectangle(active ? Palette.PosBandActive : Palette.PosBand, null,
                    new Rect(x1, PosY, Math.Max(6, x2 - x1), PosH), 4, 4);

                var brush = active ? Palette.Text : Palette.PosText;
                var ft = Palette.Ft($"{seg.Hand}–{seg.Pinky}f", 11, brush, ppd, active);
                if (ft.Width + 8 > x2 - x1)
                    ft = Palette.Ft(seg.Hand.ToString(), 11, brush, ppd, active);
                if (ft.Width + 6 <= x2 - x1)
                    dc.DrawText(ft, new Point(x1 + 4, PosY + (PosH - ft.Height) / 2));
            }

            // ノート(TAB)
            for (int i = 0; i < a.Notes.Count; i++)
            {
                var n = a.Notes[i];
                if (n.T + n.D < tMin || n.T > tMax) continue;
                double x = T2X(n.T);
                double nw = NoteWidth(n, PxPerSec);
                double y = StringY(n.StringIndex, top, bottom);
                var st = Session?.NoteStates[i] ?? NoteStatus.Pending;
                bool active = n.T - 0.05 <= t && t <= n.T + Math.Max(0.35, n.D);

                Brush fill = Palette.NoteFill;
                Brush txt = Palette.NoteText;
                if (st == NoteStatus.Hit) fill = Palette.Ok;
                else if (st == NoteStatus.Miss) { fill = Palette.Ng; txt = Palette.Text; }
                else if (x + nw < HitX) fill = Palette.NotePast;

                if (n.TimingOnly)
                {
                    // ストローク: 弦をまたぐ縦の帯に向きの矢印。ブラッシングは ×
                    y = (top + bottom) / 2;
                    dc.DrawRoundedRectangle(fill, active && st == NoteStatus.Pending ? ActivePen : null,
                        new Rect(x, top - 6, 24, bottom - top + 12), 6, 6);
                    DrawStroke(dc, n, new Point(x + 12, y), (bottom - top) * 0.36, txt);
                    // 矢印は TAB の向き(上が 1弦)なので、ダウンが上向きになる。取り違えないよう文字も添える
                    if (n.Technique != Technique.Brush)
                        Palette.DrawTextCentered(dc, n.PickUp ? "U" : "D", 13, txt, x + 12, bottom - 4, ppd, bold: true);
                    nw = 24;
                }
                else
                {
                    if (n.IsLegato && i > 0) DrawTie(dc, T2X(a.Notes[i - 1].T) + 14, x + 14, y - 12);
                    dc.DrawRoundedRectangle(fill,
                        active && st == NoteStatus.Pending ? ActivePen : null,
                        new Rect(x, y - 10, nw, 20), 6, 6);
                    // クイズでは番号の代わりに音名を出す
                    Palette.DrawTextCentered(dc, a.Quiz ? n.Name.TrimEnd('0', '1', '2', '3', '4', '5', '6') : n.Fret.ToString(), 13, txt,
                        x + Math.Min(nw / 2, 14), y, ppd, bold: true);
                    if (TechLabel(n) is { } label)
                        Palette.DrawTextCentered(dc, label, 11, Palette.Warn, x + 14 + (n.IsLegato ? -6 : 0), y - 18, ppd, bold: true);
                }
                if (a.ShowPicking && !n.TimingOnly && !n.IsLegato) DrawPick(dc, new Point(x + 13, bottom + 7), n.PickUp);

                // 幅があるノートには使う指(人/中/薬/小)も添える
                if (nw >= 48 && n.Finger > 0 && !a.Quiz)
                    Palette.DrawTextCentered(dc, ChordShapes.FingerNames[n.Finger], 10, txt,
                        x + nw - 11, y, ppd);

                // 判定直後のフローティング表示(PERFECT / GOOD / MISS)
                if (Session != null && st != NoteStatus.Pending)
                {
                    double age = t - Session.JudgedAt[i];
                    if (age >= 0 && age < 0.8)
                    {
                        (string gtxt, Brush gb) = st == NoteStatus.Miss
                            ? (Session.PlayedMidi[i] > 0
                                ? $"MISS({a.KeyAt(n.T)?.SpellNote(Session.PlayedMidi[i]) ?? MusicNames.NoteName(Session.PlayedMidi[i])})"
                                : "MISS", (Brush)Palette.Ng)
                            : Session.IsOctaveOff(i) && Session.Difficulty != Difficulty.Easy
                                ? ("GOOD 8va違い", Palette.Warn)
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
