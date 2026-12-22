using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GuitarTrainer.Core.Audio.Effects;
using GuitarTrainer.Core.Learning;
using Track = GuitarTrainer.Core.Learning.Track;

namespace GuitarTrainer.App.Controls;

/// <summary>
/// レッスン画面。上に「今日の練習」、左にコースとレッスン一覧、右に解説と押さえる場所の図。
/// 開始の要求だけを Start イベントで出し、再生・判定・記録は MainWindow が行う。
/// </summary>
public sealed class LessonView : UserControl
{
    public event Action<Lesson, int>? Start;
    /// <summary>レッスンに合う音(エフェクターの設定)への切り替えを求められた。</summary>
    public event Action<string>? ToneChosen;

    Progress _progress = new();
    Track _track = Curriculum.Tracks[0];
    Lesson _lesson = Curriculum.Tracks[0].Lessons[0];
    bool _filling;

    readonly TextBlock _summary = Text("", 13, Palette.Text);
    readonly ComboBox _goal = new() { Width = 190, VerticalAlignment = VerticalAlignment.Center };
    readonly UniformGrid _today = new() { Rows = 1 };
    readonly WrapPanel _tracks = new() { Margin = new Thickness(0, 10, 0, 8) };
    readonly StackPanel _list = new();
    readonly StackPanel _detail = new();
    readonly StackPanel _foot = new();
    readonly FretboardControl _board = new() { Height = 215, Margin = new Thickness(0, 6, 0, 0) };
    readonly ComboBox _bpm = new() { Width = 110, VerticalAlignment = VerticalAlignment.Center, Name = "lessonBpm" };

    public LessonView()
    {
        var root = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            root.RowDefinitions.Add(new RowDefinition { Height = h });

        var head = new DockPanel { Margin = new Thickness(2, 0, 2, 8) };
        var goalPanel = new StackPanel { Orientation = Orientation.Horizontal };
        goalPanel.Children.Add(Text("目標 ", 12, Palette.Dim));
        goalPanel.Children.Add(_goal);
        DockPanel.SetDock(goalPanel, Dock.Right);
        head.Children.Add(goalPanel);
        head.Children.Add(_summary);
        root.Children.Add(head);

        Grid.SetRow(_today, 1);
        root.Children.Add(_today);
        Grid.SetRow(_tracks, 2);
        root.Children.Add(_tracks);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        // 開始ボタンは、解説が長くてもいつも見えるように下に固定する
        var right = new DockPanel();
        DockPanel.SetDock(_foot, Dock.Bottom);
        right.Children.Add(_foot);
        right.Children.Add(new ScrollViewer { Content = _detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var card = Card(right);
        card.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(card, 1);
        body.Children.Add(card);
        Grid.SetRow(body, 3);
        root.Children.Add(body);
        Content = root;

        _goal.ItemsSource = Curriculum.Goals.Select(g => g.Name).ToList();
        _goal.SelectionChanged += (_, _) =>
        {
            if (_filling || _goal.SelectedIndex < 0) return;
            _progress.Goal = Curriculum.Goals[_goal.SelectedIndex].Id;
            GoalChanged?.Invoke();
            Refresh();
        };
    }

    public event Action? GoalChanged;

    /// <summary>記録を読み直して表示する。lesson を渡すと、そのレッスンを開く。</summary>
    public void Show(Progress progress, Lesson? lesson = null)
    {
        _progress = progress;
        lesson ??= progress.Next();
        if (lesson != null) (_lesson, _track) = (lesson, Curriculum.TrackOf(lesson));
        Refresh();
    }

    void Refresh()
    {
        _filling = true;
        _goal.SelectedIndex = Math.Max(0, Array.FindIndex(Curriculum.Goals, g => g.Id == _progress.Goal));
        _filling = false;

        var today = DateOnly.FromDateTime(DateTime.Now);
        int passed = Curriculum.All.Count(_progress.Passed), all = Curriculum.All.Count();
        int week = _progress.Days.Where(d => d.Key > today.AddDays(-7)).Sum(d => d.Value);
        int streak = _progress.Streak(today);
        _summary.Text = (streak > 0 ? $"🔥 {streak} 日連続   " : "") +
                        $"合格 {passed} / {all}   今週の練習 {week / 60} 分   今日 {_progress.Days.GetValueOrDefault(today) / 60} 分";

        _today.Children.Clear();
        foreach (var item in _progress.Today(today))
        {
            var p = new StackPanel();
            p.Children.Add(Text($"今日の練習 ・ {item.Label}", 11, Palette.Warn));
            p.Children.Add(Text(item.Lesson.Title, 15, Palette.Text, bold: true));
            int bpm = _progress.SuggestBpm(item.Lesson);
            p.Children.Add(Text($"{item.Why} ・ {bpm} BPM", 11, Palette.Dim));
            var l = item.Lesson;
            var b = new Button { Content = _progress.Passed(l) ? "弾く" : "解説を読む", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            b.Click += (_, _) => { if (_progress.Passed(l)) Start?.Invoke(l, bpm); else Open(l); };
            p.Children.Add(b);
            var c = Card(p);
            c.Margin = new Thickness(0, 0, 8, 0);
            _today.Children.Add(c);
        }

        _tracks.Children.Clear();
        foreach (var t in Curriculum.Tracks)
        {
            var b = new ToggleButton
            {
                Style = (Style)Application.Current.FindResource("TabButton"), IsChecked = t == _track, ToolTip = t.Desc,
                Content = $"{t.Title}  {t.Lessons.Count(_progress.Passed)}/{t.Lessons.Length}", Margin = new Thickness(0, 0, 6, 0),
            };
            void Pick(object _, RoutedEventArgs __) => Open(t.Lessons.FirstOrDefault(l => !_progress.Passed(l)) ?? t.Lessons[0]);
            b.Checked += Pick;
            b.Unchecked += Pick;
            _tracks.Children.Add(b);
        }

        _list.Children.Clear();
        foreach (var l in _track.Lessons)
        {
            var row = new DockPanel();
            var stars = Text(Stars(_progress.StarsOf(l)), 13, Palette.Warn);
            DockPanel.SetDock(stars, Dock.Right);
            row.Children.Add(stars);
            var names = new StackPanel();
            names.Children.Add(Text(l.Title, 13, Palette.Text, bold: l == _lesson));
            names.Children.Add(Text(l.Goal, 11, Palette.Dim));
            row.Children.Add(names);
            var b = new Button
            {
                Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 6, 5),
                Style = (Style)Application.Current.FindResource("RowButton"),
            };
            if (l == _lesson) b.BorderBrush = Palette.Accent;
            b.Click += (_, _) => Open(l);
            _list.Children.Add(b);
        }
        ShowDetail();
    }

    void Open(Lesson l)
    {
        (_lesson, _track) = (l, Curriculum.TrackOf(l));
        Refresh();
    }

    void ShowDetail()
    {
        var l = _lesson;
        _detail.Children.Clear();
        _foot.Children.Clear();
        _detail.Children.Add(Text(l.Title, 21, Palette.Text, bold: true));
        _detail.Children.Add(Text(l.Goal, 13, Palette.Accent, margin: new Thickness(0, 2, 0, 8)));
        for (int i = 0; i < l.Steps.Length; i++)
            _detail.Children.Add(Text($"{i + 1}.  {l.Steps[i]}", 14, Palette.Text, margin: new Thickness(0, 0, 0, 5)));
        if (l.Watch != "")
            _detail.Children.Add(Text("つまずいたら:  " + l.Watch, 13, Palette.Warn, margin: new Thickness(0, 4, 0, 4)));

        // 押さえる場所
        var a = LessonBuilder.Preview(l);
        if (a.Chords.Count > 0 && a.Notes.All(n => n.TimingOnly))
        {
            var chords = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var c in a.Chords.DistinctBy(c => c.Label).Take(7))
            {
                var p = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
                p.Children.Add(Text(c.Label, 15, Palette.Text, bold: true, center: true));
                p.Children.Add(new ChordDiagramControl { Chord = c, Width = 128, Height = 112 });
                chords.Children.Add(p);
            }
            _detail.Children.Add(chords);
            _detail.Children.Add(Text("人=人差し指  中=中指  薬=薬指  小=小指   ×=弾かない  ○=開放弦", 11, Palette.Dim));
        }
        else if (!l.Quiz)
        {
            _board.Preview = a.Notes;
            _board.Analysis = a;
            _detail.Children.Add(_board);
            _board.InvalidateVisual();
        }

        // 開始
        int suggest = _progress.SuggestBpm(l);
        var tempos = Enumerable.Range(0, 40).Select(i => 40 + i * 5).Where(b => b >= Math.Max(40, l.Bpm - 20) && b <= l.GoalBpm + 20)
            .Append(suggest).Distinct().Order().ToList();
        _bpm.ItemsSource = tempos.Select(b => b == l.GoalBpm ? $"{b}(目標)" : b.ToString()).ToList();
        _bpm.SelectedIndex = tempos.IndexOf(suggest);

        var go = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var start = new Button { Content = "▶ 練習する", Padding = new Thickness(26, 7, 26, 7), FontSize = 15, Background = Palette.Accent, Foreground = Palette.NoteText };
        start.Click += (_, _) => Start?.Invoke(l, tempos[Math.Max(0, _bpm.SelectedIndex)]);
        go.Children.Add(start);
        go.Children.Add(Text("   BPM ", 12, Palette.Dim));
        if (_bpm.Parent is Panel old) old.Children.Remove(_bpm);
        go.Children.Add(_bpm);
        go.Children.Add(Text("   70% で合格 ★ / 85% ★★ / 95% ★★★", 12, Palette.Dim));
        var preset = PedalBoard.Presets.First(p => p.Id == Curriculum.ToneFor(l));
        var tone = new Button { Content = $"🎛 {preset.Name}の音にする", Margin = new Thickness(14, 0, 0, 0), ToolTip = $"{preset.Desc}\nエフェクターをこの設定に切り替えます(自分の設定は「マイボード」に残ります)" };
        tone.Click += (_, _) => ToneChosen?.Invoke(preset.Id);
        go.Children.Add(tone);
        _foot.Children.Add(go);
        if (_progress.Lessons.TryGetValue(l.Id, out var r))
            _foot.Children.Add(Text($"これまで {r.Plays} 回 ・ 最高 {r.BestAccuracy:P0}" +
                                      (r.BestBpm > 0 ? $" ・ 合格した速さ {r.BestBpm} BPM" : ""), 12, Palette.Dim, margin: new Thickness(0, 8, 0, 0)));
    }

    public static string Stars(int n) => new string('★', n) + new string('☆', 3 - n);

    static TextBlock Text(string s, double size, Brush brush, bool bold = false, Thickness margin = default, bool center = false) => new()
    {
        Text = s, FontSize = size, Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = margin,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
    };

    static Border Card(UIElement child) => new() { Style = (Style)Application.Current.FindResource("Card"), Child = child };
}
