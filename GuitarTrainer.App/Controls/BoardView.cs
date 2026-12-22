using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GuitarTrainer.Core.Audio.Effects;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// エフェクターボードの画面。左上から順に信号が流れる。
/// 音を出す・止める・保存するのは MainWindow。ここでは操作をイベントで知らせるだけ。
/// </summary>
public sealed class BoardView : UserControl
{
    /// <summary>つまみ・並び・オンオフが変わった。引数は、いま踏んでオンにしたエフェクター(なければ null)。</summary>
    public event Action<Pedal?>? Edited;
    /// <summary>"" は自分の設定に戻す。</summary>
    public event Action<string>? PresetChosen;
    public event Action<bool>? DemoToggled;

    PedalBoard _board = null!;
    readonly ComboBox _preset = new() { Width = 220, VerticalAlignment = VerticalAlignment.Center, Name = "boardPreset" };
    readonly ToggleButton _demo = new() { Content = "♪ ギターなしで試聴", Margin = new Thickness(12, 0, 0, 0), Name = "demoToggle" };
    readonly TextBlock _desc = Text("", 12, Palette.Dim);
    readonly Slider _input = new() { Minimum = -12, Maximum = 24, Width = 110, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
    readonly TextBlock _inputText = Text("", 12, Palette.Text);
    readonly ProgressBar _meter = new() { Width = 110, Height = 8, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Ok, Background = Palette.Panel, BorderBrush = Palette.Line };
    readonly WrapPanel _pedals = new();
    bool _filling;

    public BoardView()
    {
        var bar = new WrapPanel { Margin = new Thickness(2, 0, 0, 4) };
        void Label(string s, double left = 0) => bar.Children.Add(Text(s, 12, Palette.Dim, margin: new Thickness(left, 0, 6, 0)));
        Label("おすすめの音");
        bar.Children.Add(_preset);
        _demo.Style = (Style)Application.Current.FindResource("TabButton");
        bar.Children.Add(_demo);
        var off = new Button { Content = "全部オフ", Margin = new Thickness(8, 0, 0, 0), Name = "allOffBtn" };
        bar.Children.Add(off);
        Label("入力の大きさ", 18);
        bar.Children.Add(_input);
        bar.Children.Add(_inputText);
        Label("出力", 18);
        bar.Children.Add(_meter);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        _desc.Margin = new Thickness(2, 0, 0, 8);
        DockPanel.SetDock(_desc, Dock.Top);
        root.Children.Add(_desc);
        var note = Text("「〜系」は手本にした実機の名前です。回路や公開されている仕様をもとに独自に作ったもので、各メーカーの製品ではなく、提携もありません。", 11, Palette.Dim);
        note.Margin = new Thickness(2, 6, 0, 0);
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(note);
        root.Children.Add(new ScrollViewer { Content = _pedals, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        _input.ToolTip = "強く弾いても出力の棒が振り切れない範囲で上げる。歪みの深さも変わる";
        // Click ではなく状態の変化を見る(読み上げソフト等からの切り替えでは Click が起きない)
        void DemoChanged(object _, RoutedEventArgs __) { if (!_filling) DemoToggled?.Invoke(_demo.IsChecked == true); }
        _demo.Checked += DemoChanged;
        _demo.Unchecked += DemoChanged;
        off.Click += (_, _) =>
        {
            foreach (var p in _board.All) p.On = false;
            Build();
            Edited?.Invoke(null);
        };
        _preset.SelectionChanged += (_, _) =>
        {
            if (_filling || _preset.SelectedIndex < 0) return;
            PresetChosen?.Invoke(_preset.SelectedIndex == 0 ? "" : PedalBoard.Presets[_preset.SelectedIndex - 1].Id);
        };
        _input.ValueChanged += (_, _) =>
        {
            _inputText.Text = $" {_input.Value:+0;-0;0} dB";
            if (_filling) return;
            _board.SetInput(_input.Value);
            Edited?.Invoke(null);
        };
    }

    public bool DemoOn
    {
        set
        {
            bool f = _filling;
            _filling = true;
            _demo.IsChecked = value;
            _filling = f;
        }
    }

    public void Tick(bool running) => _meter.Value = running ? _board.OutPeak : 0;

    /// <summary>ボードの状態を画面に写す。presetId="" は自分の設定。</summary>
    public void Show(PedalBoard board, string presetId)
    {
        _board = board;
        Label(presetId);
        _filling = true;
        _input.Value = board.InputDb;
        _inputText.Text = $" {_input.Value:+0;-0;0} dB";
        _filling = false;
        Build();
    }

    /// <summary>選んでいる音の名前と説明だけを書き換える(つまみを回している最中でも呼べる)。</summary>
    public void Label(string presetId)
    {
        _filling = true;
        _preset.ItemsSource ??= PedalBoard.Presets.Select(p => p.Name).Prepend("マイボード(自分の設定)").ToList();
        int i = Array.FindIndex(PedalBoard.Presets, p => p.Id == presetId);
        _preset.SelectedIndex = i + 1;
        _desc.Text = (i >= 0 ? PedalBoard.Presets[i].Desc : "自分で組んだ音。おすすめの音を選んでも、この設定は残ります") +
                     "   ・   信号は左上から順に流れます。◀ ▶ で並べ替え";
        _filling = false;
    }

    void Build()
    {
        _pedals.Children.Clear();
        int no = 1;
        foreach (var p in _board.Chain) _pedals.Children.Add(Card(p, no++));
    }

    Border Card(Pedal p, int no)
    {
        bool amp = p is AmpPedal;
        int cols = p.Knobs.Length > 6 ? 4 : 3;
        var body = new StackPanel();

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var move = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, dir, name) in new[] { ("◀", -1, "前へ"), ("▶", 1, "後ろへ") })
        {
            var b = new Button { Content = label, Padding = new Thickness(5, 0, 5, 0), FontSize = 10, Margin = new Thickness(3, 0, 0, 0), ToolTip = $"信号の順番を{name}動かす" };
            b.Click += (_, _) => { _board.Move(p, dir); Build(); Edited?.Invoke(null); };
            move.Children.Add(b);
        }
        DockPanel.SetDock(move, Dock.Right);
        head.Children.Add(move);
        head.Children.Add(Text($"{no}", 11, Palette.Dim));
        body.Children.Add(head);
        body.Children.Add(Text(p.Name, 13, Palette.Text, bold: true));
        body.Children.Add(Text(p.Model, 11, Palette.Dim));

        var knobs = new UniformGrid { Columns = cols, Margin = new Thickness(0, 6, 0, 2) };
        var switches = new StackPanel();
        foreach (var k in p.Knobs)
        {
            if (k.IsSwitch)
            {
                var b = new Button { Padding = new Thickness(6, 2, 6, 2), FontSize = 11, Margin = new Thickness(0, 2, 0, 0), Content = $"{k.Name}: {k.Choices[k.Index]}", ToolTip = "クリックで切り替え" };
                b.Click += (_, _) =>
                {
                    k.Value = (k.Index + 1) % k.Choices.Length;
                    b.Content = $"{k.Name}: {k.Choices[k.Index]}";
                    Edited?.Invoke(null);
                };
                switches.Children.Add(b);
                continue;
            }
            var c = new KnobControl(k);
            c.Changed += () => Edited?.Invoke(null);
            knobs.Children.Add(c);
        }
        if (knobs.Children.Count > 0) body.Children.Add(knobs);
        body.Children.Add(switches);

        var card = new Border
        {
            Width = cols * 54 + 22, Height = 236, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 6, 10, 8), CornerRadius = new CornerRadius(8),
            Background = Palette.Panel, BorderThickness = new Thickness(1, 5, 1, 1), ToolTip = p.Desc,
        };
        var layout = new DockPanel();
        if (amp)
        {
            body.Children.Add(Text(p.On ? "種類は画面上の「アンプ」で選びます。歪みペダルの後ろ、残響の前が基本の位置です。"
                                        : "いまはオフ。画面上の「アンプ」で選んでください。", 11, Palette.Dim, margin: new Thickness(0, 10, 0, 0)));
        }
        else
        {
            // 踏むスイッチ
            var foot = new ToggleButton
            {
                Style = (Style)Application.Current.FindResource("TabButton"), IsChecked = p.On, Content = p.On ? "● ON" : "○ OFF",
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            System.Windows.Automation.AutomationProperties.SetName(foot, p.Name);
            void Stomp(object _, RoutedEventArgs __)
            {
                p.On = foot.IsChecked == true;
                foot.Content = p.On ? "● ON" : "○ OFF";
                Paint();
                Edited?.Invoke(p.On ? p : null);
            }
            foot.Checked += Stomp;
            foot.Unchecked += Stomp;
            DockPanel.SetDock(foot, Dock.Bottom);
            layout.Children.Add(foot);
        }
        layout.Children.Add(body);
        card.Child = layout;
        void Paint()
        {
            card.BorderBrush = Palette.Brush(p.Color);
            body.Opacity = p.On ? 1 : 0.5;
        }
        Paint();
        return card;
    }

    static TextBlock Text(string s, double size, Brush brush, bool bold = false, Thickness margin = default) => new()
    {
        Text = s, FontSize = size, Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = margin, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };
}
