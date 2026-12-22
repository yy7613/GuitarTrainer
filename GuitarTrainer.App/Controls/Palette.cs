using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GuitarTrainer.App.Controls;

/// <summary>描画コントロール共通の色・フォント・テキスト生成。</summary>
public static class Palette
{
    public static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static Pen Pen(Brush b, double width)
    {
        var p = new Pen(b, width);
        p.Freeze();
        return p;
    }

    public static readonly SolidColorBrush Panel = Brush("#1B1E27");
    public static readonly SolidColorBrush Line = Brush("#333A4D");
    public static readonly SolidColorBrush Text = Brush("#E8EAF0");
    public static readonly SolidColorBrush Dim = Brush("#8B93A7");
    public static readonly SolidColorBrush Accent = Brush("#4DA3FF");
    public static readonly SolidColorBrush Ok = Brush("#34D17B");
    public static readonly SolidColorBrush Ng = Brush("#E5484D");
    public static readonly SolidColorBrush Warn = Brush("#F5A524");
    public static readonly SolidColorBrush Cyan = Brush("#4DD7FF");
    public static readonly SolidColorBrush NoteFill = Brush("#E8EAF0");
    public static readonly SolidColorBrush NotePast = Brush("#6B7387");
    public static readonly SolidColorBrush NoteText = Brush("#12141A");
    public static readonly SolidColorBrush Wood = Brush("#241D18");
    public static readonly SolidColorBrush Nut = Brush("#D8D3C8");
    public static readonly SolidColorBrush FretWire = Brush("#54504A");
    public static readonly SolidColorBrush Inlay = Brush("#48D8D3C8");
    public static readonly SolidColorBrush StringPlain = Brush("#C8CCD8");
    public static readonly SolidColorBrush StringWound = Brush("#B8A06A");
    public static readonly SolidColorBrush ChordBand = Brush("#294DA3FF");
    public static readonly SolidColorBrush ChordBandActive = Brush("#524DA3FF");
    public static readonly SolidColorBrush ChordBandHit = Brush("#4034D17B");
    public static readonly SolidColorBrush ChordBandMiss = Brush("#38E5484D");
    public static readonly SolidColorBrush BeatLine = Brush("#1F8B93A7");
    public static readonly SolidColorBrush BarLine = Brush("#4D8B93A7");
    public static readonly SolidColorBrush PosBand = Brush("#33B48CFF");        // ポジション帯(紫)
    public static readonly SolidColorBrush PosBandActive = Brush("#73B48CFF");
    public static readonly SolidColorBrush PosText = Brush("#D9C8FF");
    public static readonly SolidColorBrush PosFill = Brush("#1CF5A524");        // 指板のポジション枠
    public static readonly SolidColorBrush PosFrame = Brush("#8CF5A524");
    public static readonly SolidColorBrush PosNextFrame = Brush("#66F5A524");

    public static readonly SolidColorBrush ScaleDot = Brush("#D0303644");       // 指板のスケール音
    public static readonly SolidColorBrush ScaleText = Brush("#A9B1C6");

    /// <summary>指ごとの色(0=開放, 1=人差し指 … 4=小指)。レッスンの図で使う。</summary>
    public static readonly SolidColorBrush[] Fingers =
        [Brush("#C8CCD8"), Brush("#4DA3FF"), Brush("#34D17B"), Brush("#F5A524"), Brush("#F07AC0")];

    static readonly Typeface Font = new(new FontFamily("Segoe UI, Yu Gothic UI"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface FontBold = new(new FontFamily("Segoe UI, Yu Gothic UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    public static FormattedText Ft(string s, double size, Brush brush,
                                   double ppd, bool bold = false)
    {
        return new FormattedText(s, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, bold ? FontBold : Font, size, brush, ppd);
    }

    /// <summary>中央揃えでテキスト描画。</summary>
    public static void DrawTextCentered(DrawingContext dc, string s, double size,
        Brush brush, double x, double y, double ppd, bool bold = false)
    {
        var ft = Ft(s, size, brush, ppd, bold);
        dc.DrawText(ft, new Point(x - ft.Width / 2, y - ft.Height / 2));
    }
}
