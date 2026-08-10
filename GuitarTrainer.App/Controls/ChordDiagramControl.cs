using System.Windows;
using System.Windows.Media;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.App.Controls;

/// <summary>コードダイアグラム(縦型チャート、左が6弦)。</summary>
public sealed class ChordDiagramControl : FrameworkElement
{
    ChordSegment? _chord;
    public ChordSegment? Chord
    {
        get => _chord;
        set
        {
            if (!ReferenceEquals(_chord, value))
            {
                _chord = value;
                InvalidateVisual();
            }
        }
    }

    static readonly Pen GridPen = Palette.Pen(Palette.Dim, 1);
    static readonly Pen NutPen = Palette.Pen(Palette.Dim, 4);
    static readonly Pen OpenPen = Palette.Pen(Palette.Text, 1.6);
    static readonly Pen MutePen = Palette.Pen(Palette.Ng, 1.6);

    protected override Size MeasureOverride(Size _) => new(150, 120);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40 || Chord == null) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var frets = Chord.Frets;
        var fingers = ChordShapes.FingersFor(Chord.Root, Chord.Quality);
        var played = frets.Where(f => f > 0).ToArray();
        int baseFret = played.Length > 0 && played.Max() > 4 ? played.Min() : 1;

        double left = 28, right = w - 18, top = 18, bottom = h - 8;
        double ColX(int s) => left + s / 5.0 * (right - left);
        double RowY(double r) => top + r / 4.0 * (bottom - top);

        for (int s = 0; s < 6; s++)
            dc.DrawLine(GridPen, new Point(ColX(s), top), new Point(ColX(s), bottom));
        for (int r = 0; r <= 4; r++)
            dc.DrawLine(r == 0 && baseFret == 1 ? NutPen : GridPen,
                new Point(left, RowY(r)), new Point(right, RowY(r)));
        if (baseFret > 1)
            dc.DrawText(Palette.Ft($"{baseFret}fr", 11, Palette.Dim, ppd), new Point(1, top - 3));

        // バレー(同じ指・同じフレットが2弦以上)は帯でつなぐ
        foreach (var g in Enumerable.Range(0, 6)
                     .Where(s => frets[s] > 0 && fingers[s] > 0)
                     .GroupBy(s => (fingers[s], frets[s]))
                     .Where(g => g.Count() >= 2))
        {
            double y = RowY(g.Key.Item2 - baseFret + 0.5);
            double x1 = ColX(g.Min()), x2 = ColX(g.Max());
            dc.DrawRoundedRectangle(Palette.Ok, null,
                new Rect(x1 - 6, y - 6, x2 - x1 + 12, 12), 6, 6);
        }

        for (int s = 0; s < 6; s++)
        {
            double x = ColX(s);
            int f = frets[s];
            if (f < 0)
            {
                dc.DrawLine(MutePen, new Point(x - 4, 3), new Point(x + 4, 11));
                dc.DrawLine(MutePen, new Point(x - 4, 11), new Point(x + 4, 3));
            }
            else if (f == 0)
            {
                dc.DrawEllipse(null, OpenPen, new Point(x, 8), 4, 4);
            }
            else
            {
                double y = RowY(f - baseFret + 0.5);
                dc.DrawEllipse(Palette.Ok, null, new Point(x, y), 8.5, 8.5);
                if (fingers[s] > 0)
                    Palette.DrawTextCentered(dc, ChordShapes.FingerNames[fingers[s]],
                        10, Palette.NoteText, x, y, ppd, bold: true);
            }
        }
    }
}
