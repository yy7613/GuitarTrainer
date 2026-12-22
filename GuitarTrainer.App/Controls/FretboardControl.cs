using System.Windows;
using System.Windows.Media;
using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Game;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// 指板ビュー。押さえる場所を光らせる(コード=緑、メロディー=橙)。
/// メロディーでは今のポジション(人差し指〜小指の 4 フレット)を枠で囲み、
/// 各フレット列の上に 人/中/薬/小 を出す。次のポジションが違えば破線枠で予告。
/// 検出中の音は水色リングで表示。下が6弦(低音E)—— TAB・ハイウェイと同じ向き。
/// </summary>
public sealed class FretboardControl : FrameworkElement
{
    public AnalysisResult? Analysis;
    public double CurrentTime;
    public bool ChordMode;
    public GameSession? Session;  // 音名クイズの答え合わせに使う
    /// <summary>設定すると、譜面で使う場所を全部まとめて指の色で示す(レッスンの解説用)。</summary>
    public IReadOnlyList<NoteEvent>? Preview;
    public bool ShowScale;        // いまの調(練習ガイドではそのスケール)の音を薄く重ねる
    public double DetectedMidi;   // <=0 で非表示

    const int FretCount = MusicNames.MaxFret;   // 譜面に出うる最終フレットまで描く
    const double Left = 52, Right = 12, Top = 46, Bottom = 26;

    static readonly Pen FretPen = Palette.Pen(Palette.FretWire, 2);
    static readonly Pen MutePen = Palette.Pen(Palette.Ng, 2);
    static readonly Pen NextPen = Palette.Pen(Palette.Warn, 2.5);
    static readonly Pen DetectPen = Palette.Pen(Palette.Cyan, 2.5);
    static readonly Pen PosPen = Palette.Pen(Palette.PosFrame, 1.5);
    static readonly Pen ScaleRootPen = Palette.Pen(Palette.Warn, 1.4);
    static readonly Pen NextPosPen;

    static FretboardControl()
    {
        NextPosPen = new Pen(Palette.PosNextFrame, 1.5) { DashStyle = DashStyles.Dash };
        NextPosPen.Freeze();
    }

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
        foreach (int f in (int[])[3, 5, 7, 9, 15, 17, 19])
            dc.DrawEllipse(Palette.Inlay, null,
                new Point((FretX(f - 1, w) + FretX(f, w)) / 2, midY), 5, 5);
        foreach (double dy in (double[])[-22, 22])
            dc.DrawEllipse(Palette.Inlay, null,
                new Point((FretX(11, w) + FretX(12, w)) / 2, midY + dy), 5, 5);
        foreach (int f in (int[])[3, 5, 7, 9, 12, 15, 17, 19])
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
        // ポジション枠: 人差し指(hand)〜小指(hand+3)の 4 フレット列
        void PositionFrame(int hand, Brush? fill, Pen pen)
        {
            if (hand < 1 || hand + 3 > FretCount) return;
            dc.DrawRoundedRectangle(fill, pen,
                new Rect(FretX(hand - 1, w) + 1, top - 10, FretX(hand + 3, w) - FretX(hand - 1, w) - 2,
                         bottom - top + 20), 4, 4);
        }

        if (Preview != null)
        {
            // 同じ場所を違う指で押さえることがあるので、最初に出てくる指で代表させる
            foreach (var n in Preview.Where(n => !n.TimingOnly).DistinctBy(n => (n.StringIndex, n.Fret)))
            {
                bool touch = n.Fret == 0 || n.Technique is Technique.Harmonic or Technique.Tap;
                var color = Palette.Fingers[touch ? 0 : n.Finger];
                if (touch) Dot(n.StringIndex, n.Fret, Palette.Panel, Palette.Pen(color, 2),
                    n.Technique == Technique.Tap ? "右" : n.Technique == Technique.Harmonic ? "◇" : "0", color);
                else Dot(n.StringIndex, n.Fret, color, null, ChordShapes.FingerNames[n.Finger], null);
            }
            double lx = Left;
            foreach (var (k, name) in new[] { (1, "人差し指"), (2, "中指"), (3, "薬指"), (4, "小指"), (0, "開放弦") })
            {
                dc.DrawEllipse(k == 0 ? null : Palette.Fingers[k], k == 0 ? Palette.Pen(Palette.Fingers[0], 1.5) : null, new Point(lx + 6, 14), 6, 6);
                var ft = Palette.Ft(name, 12, Palette.Text, ppd);
                dc.DrawText(ft, new Point(lx + 17, 6));
                lx += ft.Width + 36;
            }
            return;
        }

        // スケールの音: 主音は橙の輪、ほかは薄い丸。上に重なるノートの邪魔をしない大きさにする
        if (ShowScale && Analysis is { Quiz: false } sa && sa.KeyAt(CurrentTime) is { } key)
        {
            var scale = sa.Scale ?? key.Scale;
            for (int s = 0; s < 6; s++)
                for (int f = 0; f <= FretCount; f++)
                {
                    int m = MusicNames.OpenStrings[s] + f;
                    if (!scale.Contains(key.Tonic, m)) continue;
                    bool root = MusicKey.Mod12(m - key.Tonic) == 0;
                    double y = StringY(s, top, bottom);
                    double x = f == 0 ? Left - 16 : (FretX(f - 1, w) + FretX(f, w)) / 2;
                    dc.DrawEllipse(Palette.ScaleDot, root ? ScaleRootPen : null, new Point(x, y), 8.5, 8.5);
                    Palette.DrawTextCentered(dc, key.Spell(m), 9, root ? Palette.Warn : Palette.ScaleText, x, y, ppd);
                }
        }

        NoteEvent? snapTarget = null;   // 検出ドットの表示先を寄せるターゲット
        if (Analysis is { } a)
        {
            // ストロークの教材は単音の譜面だが、左手で押さえるのはコード
            if (ChordMode || (a.Notes.Count > 0 && a.Notes[0].TimingOnly))
            {
                var cur = a.Chords.FirstOrDefault(c => c.Start <= CurrentTime && CurrentTime < c.End);
                if (cur != null)
                {
                    var fingers = cur.Fingers;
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

                // 音名クイズ: 判定が済むまで場所を見せない
                if (a.Quiz && Session != null)
                {
                    int i = cur == null ? -1 : a.Notes.IndexOf(cur);
                    if (i >= 0 && Session.NoteStates[i] == NoteStatus.Pending) cur = null;
                    next = null;
                }

                // 今のポジション枠 + 指の列ラベル + 見出し。次が別ポジションなら破線で予告
                if (cur != null && cur.Hand >= 1)
                {
                    bool shifting = next != null && next.Hand != cur.Hand;
                    PositionFrame(cur.Hand, Palette.PosFill, PosPen);
                    if (shifting) PositionFrame(next!.Hand, null, NextPosPen);
                    for (int k = 0; k < 4; k++)
                    {
                        int f = cur.Hand + k;
                        Palette.DrawTextCentered(dc, ChordShapes.FingerNames[k + 1], 11, Palette.Warn,
                            (FretX(f - 1, w) + FretX(f, w)) / 2, Top - 13, ppd, bold: true);
                    }
                    string head = $"ポジション {cur.Hand}–{cur.Hand + 3}f" +
                                  $"(人差し指 {cur.Hand}f 〜 小指 {cur.Hand + 3}f)";
                    dc.DrawText(Palette.Ft(head, 12, Palette.Text, ppd), new Point(Left, 6));
                    if (shifting)
                    {
                        var ft = Palette.Ft($"→ 次 {next!.Hand}–{next.Hand + 3}f", 12, Palette.Warn, ppd, true);
                        dc.DrawText(ft, new Point(w - Right - ft.Width, 6));
                    }
                }

                if (next != null)
                    Dot(next.StringIndex, next.Fret, Palette.Panel, NextPen,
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
