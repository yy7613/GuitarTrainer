using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using GuitarTrainer.Core.Audio.Effects;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// エフェクターのつまみ。上下ドラッグで回す(Shift で微調整)、ダブルクリックで初期位置。
/// クリックで選ぶと、矢印キーとホイールでも回せる。
/// </summary>
public sealed class KnobControl : FrameworkElement
{
    readonly Knob _knob;
    public event Action? Changed;
    Point _last;
    double _drag;

    static readonly Pen Ring = Palette.Pen(Palette.Line, 3);
    static readonly Pen Arc = Palette.Pen(Palette.Accent, 3);
    static readonly Pen Needle = Palette.Pen(Palette.Text, 2.4);
    static readonly Pen FocusPen = Palette.Pen(Palette.Accent, 1);

    public KnobControl(Knob knob)
    {
        _knob = knob;
        (Width, Height, Focusable, Cursor) = (50, 64, true, Cursors.SizeNS);
        Refresh();
    }

    public void Refresh()
    {
        ToolTip = $"{_knob.Name}  {_knob.Value * 10:F1} / 10\n上下にドラッグ(Shift で微調整)・ダブルクリックで初期位置";
        InvalidateVisual();
    }

    void Set(double v)
    {
        double old = _knob.Value;
        _knob.Value = v;
        if (_knob.Value == old) return;
        Refresh();
        Changed?.Invoke();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2) Set(_knob.Default);
        else
        {
            (_last, _drag) = (e.GetPosition(this), _knob.Value);
            CaptureMouse();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var p = e.GetPosition(this);
        _drag = Math.Clamp(_drag + (_last.Y - p.Y) / (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 800 : 160), 0, 1);
        _last = p;
        Set(_drag);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!IsKeyboardFocused) return;   // 選んでいないつまみの上では、画面のスクロールを優先する
        Set(_knob.Value + Math.Sign(e.Delta) * 0.03);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        double d = e.Key switch { Key.Up or Key.Right => 0.02, Key.Down or Key.Left => -0.02, _ => 0 };
        if (d == 0) return;
        Set(_knob.Value + d);
        e.Handled = true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip, cx = ActualWidth / 2, cy = 24, r = 18;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));   // 当たり判定
        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, FocusPen, new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), 5, 5);
        // 7 時から 5 時まで 300°
        Point At(double k, double rad) { double a = (120 + 300 * k) * Math.PI / 180; return new Point(cx + rad * Math.Cos(a), cy + rad * Math.Sin(a)); }
        void Sweep(Pen pen, double k)
        {
            if (k <= 0.001) return;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(At(0, r), false, false);
                c.ArcTo(At(k, r), new Size(r, r), 0, 300 * k > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
        Sweep(Ring, 1);
        Sweep(Arc, _knob.Value);
        dc.DrawEllipse(Palette.NoteText, null, new Point(cx, cy), 12.5, 12.5);
        dc.DrawLine(Needle, At(_knob.Value, 4), At(_knob.Value, 11));
        Palette.DrawTextCentered(dc, _knob.Name, 9.5, Palette.Text, cx, 55, ppd, bold: true);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>読み上げソフトなどからも値を読み書きできるようにする。</summary>
    sealed class Peer(KnobControl owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        protected override string GetNameCore() => owner._knob.Name;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.RangeValue ? this : base.GetPattern(p);
        public bool IsReadOnly => false;
        public double Minimum => 0;
        public double Maximum => 1;
        public double SmallChange => 0.02;
        public double LargeChange => 0.1;
        public double Value => owner._knob.Value;
        public void SetValue(double value) => owner.Set(value);
    }
}
