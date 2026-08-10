using System.Windows;
using System.Windows.Media;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.App.Controls;

/// <summary>チューナー画面(大表示)。標準チューニングの6弦チップつき。</summary>
public sealed class TunerControl : FrameworkElement
{
    public double F0;
    public bool Running;

    // 弦ごとチェックモード(MainWindow が駆動)
    public int CheckIndex = -1;              // -1 = 通常チューナー
    public bool[] CheckDone = new bool[6];
    public double CheckProgress;             // 現在の弦の確認進捗 0..1

    static readonly (string Label, int Midi)[] Strings =
        [("6弦 E2", 40), ("5弦 A2", 45), ("4弦 D3", 50),
         ("3弦 G3", 55), ("2弦 B3", 59), ("1弦 E4", 64)];

    static readonly LinearGradientBrush CentsBar;
    static readonly Pen ChipPen = Palette.Pen(Palette.Line, 1);
    static readonly Pen ChipNear = Palette.Pen(Palette.Accent, 1.5);
    static readonly Pen ChipInTune = Palette.Pen(Palette.Ok, 1.5);

    static TunerControl()
    {
        CentsBar = new LinearGradientBrush(
            [new GradientStop(Color.FromRgb(0xE5, 0x48, 0x4D), 0),
             new GradientStop(Color.FromRgb(0xF5, 0xA5, 0x24), 0.30),
             new GradientStop(Color.FromRgb(0x34, 0xD1, 0x7B), 0.46),
             new GradientStop(Color.FromRgb(0x34, 0xD1, 0x7B), 0.54),
             new GradientStop(Color.FromRgb(0xF5, 0xA5, 0x24), 0.70),
             new GradientStop(Color.FromRgb(0xE5, 0x48, 0x4D), 1)],
            new Point(0, 0.5), new Point(1, 0.5));
        CentsBar.Freeze();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 100 || h < 100) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRoundedRectangle(Palette.Panel, null, new Rect(0, 0, w, h), 10, 10);
        double cx = w / 2;

        bool fresh = Running && F0 > 0;
        double midiF = fresh ? MusicNames.HzToMidi(F0) : 0;
        int midi = (int)Math.Round(midiF);
        double cents = fresh ? (midiF - midi) * 100 : 0;
        bool inTune = fresh && Math.Abs(cents) < 5;

        // 音名
        Palette.DrawTextCentered(dc,
            fresh ? MusicNames.NoteName(midi) : "—", 92,
            inTune ? Palette.Ok : Palette.Text, cx, h * 0.24, ppd, bold: true);

        // セントバー+針
        double barW = Math.Min(440, w * 0.7), barH = 22;
        var barRect = new Rect(cx - barW / 2, h * 0.46, barW, barH);
        dc.DrawRoundedRectangle(CentsBar, null, barRect, 10, 10);
        double nx = barRect.X + barW * (0.5 + Math.Clamp(cents, -50, 50) / 100);
        dc.DrawRoundedRectangle(Palette.Text, null,
            new Rect(nx - 1.5, barRect.Y - 5, 3, barH + 10), 2, 2);
        Palette.DrawTextCentered(dc, "-50", 11, Palette.Dim, barRect.X, barRect.Bottom + 14, ppd);
        Palette.DrawTextCentered(dc, "0", 11, Palette.Dim, cx, barRect.Bottom + 14, ppd);
        Palette.DrawTextCentered(dc, "+50", 11, Palette.Dim, barRect.Right, barRect.Bottom + 14, ppd);

        // Hz / cents
        string sub = !Running ? "「入力開始」を押してください"
            : !fresh ? "弦を鳴らしてください"
            : $"{F0:F1} Hz   {(cents >= 0 ? "+" : "")}{cents:F0} cent";
        Palette.DrawTextCentered(dc, sub, 15, Palette.Dim, cx, h * 0.63, ppd);

        // 弦チップ(チェックモード中は進捗と✓を表示)。
        // 通常時の点灯は音名一致(オクターブ不問。E は近いオクターブのチップ優先)
        int chipHit = -1;
        if (fresh && CheckIndex < 0)
        {
            double bestCost = double.MaxValue;
            for (int i = 0; i < 6; i++)
            {
                double d12 = ((midiF - Strings[i].Midi) % 12 + 12) % 12;
                if (Math.Min(d12, 12 - d12) >= 0.5) continue;
                double cost = Math.Abs(midiF - Strings[i].Midi);
                if (cost < bestCost) { bestCost = cost; chipHit = i; }
            }
        }
        double chipW = 86, chipH = 40, gap = 10;
        double x0 = cx - (chipW * 6 + gap * 5) / 2;
        for (int i = 0; i < 6; i++)
        {
            var r = new Rect(x0 + i * (chipW + gap), h * 0.72, chipW, chipH);
            Pen pen = ChipPen;
            Brush fg = Palette.Dim;
            if (CheckIndex >= 0)
            {
                if (CheckDone[i]) { pen = ChipInTune; fg = Palette.Ok; }
                else if (i == CheckIndex) { pen = ChipNear; fg = Palette.Text; }
            }
            else if (i == chipHit)
            {
                pen = inTune ? ChipInTune : ChipNear;
                fg = inTune ? Palette.Ok : Palette.Text;
            }
            dc.DrawRoundedRectangle(Palette.Brush("#222633"), pen, r, 8, 8);
            Palette.DrawTextCentered(dc, Strings[i].Label, 15, fg,
                r.X + r.Width / 2, r.Y + r.Height / 2, ppd);
            if (CheckIndex >= 0 && CheckDone[i])
                Palette.DrawTextCentered(dc, "✓", 13, Palette.Ok, r.Right - 11, r.Y + 11, ppd, bold: true);
            if (i == CheckIndex && CheckProgress > 0)
                dc.DrawRoundedRectangle(Palette.Ok, null,
                    new Rect(r.X + 4, r.Bottom - 7, (r.Width - 8) * Math.Min(1, CheckProgress), 4), 2, 2);
        }

        if (CheckIndex < 0)
            Palette.DrawTextCentered(dc,
                "弦を1本ずつ鳴らしてください(標準チューニング E A D G B E)",
                12, Palette.Dim, cx, h * 0.72 + chipH + 26, ppd);
    }
}
