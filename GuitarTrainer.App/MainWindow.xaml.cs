using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GuitarTrainer.Core.Audio.Effects;
using GuitarTrainer.Core.Game;
using GuitarTrainer.Core.Learning;
using GuitarTrainer.Core;
using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;

namespace GuitarTrainer.App;

public partial class MainWindow : Window
{
    static readonly string[] AudioExts = [".mp3", ".wav", ".m4a", ".aac", ".wma", ".aiff", ".aif", ".flac", ".mp4"];

    readonly InputEngine _input = new();
    readonly Player _player = new();
    readonly MonitorEngine _monitor = new();
    readonly AppSettings _settings = AppSettings.Load();

    AnalysisResult? _analysisFull;   // 解析そのまま
    AnalysisResult? _analysis;       // 難易度フィルタ・移調の適用後(画面と判定はこちら)
    int _shift;                      // 移調(半音)
    PracticeReport? _report;
    readonly Progress _progress = Progress.Load();
    Lesson? _lesson;                 // 練習中のレッスン(曲・練習メニューでは null)
    int _lessonBpm;
    double _practiced;               // まだ記録していない練習秒数
    GameSession? _session;
    Difficulty _difficulty = Difficulty.Normal;
    string? _songName;
    string _mode = "melody";
    double _latency;
    double? _loopA, _loopB;
    string _lastChordKey = "?";
    bool _analyzing;
    bool _modeGuard;
    bool _seekGuard;
    readonly bool _uiReady;   // XAML の初期値で発火するイベントが、保存済みの設定を上書きしないように

    sealed record SongItem(string Name, bool Analyzed)
    {
        public override string ToString() => (Analyzed ? "✅ " : "🎵 ") + Name;
    }

    sealed record DeviceItem(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    sealed record Choice<T>(T Value, string Name)
    {
        public override string ToString() => Name;
    }

    public MainWindow()
    {
        InitializeComponent();
        _uiReady = true;
        _latency = _settings.LatencyMs / 1000.0;
        latencySlider.Value = _settings.LatencyMs;
        latencyText.Text = $"{_settings.LatencyMs}ms";
        volSlider.Value = _settings.Volume;
        zoomSlider.Value = _settings.PxPerSec;
        _player.Volume = (float)_settings.Volume;
        _player.Ended += (_, _) => Dispatcher.BeginInvoke(ShowResult);
        _player.SetOutputDevice(_settings.OutputDeviceId);

        _difficulty = _settings.Difficulty switch
        {
            "easy" => Difficulty.Easy,
            "hard" => Difficulty.Hard,
            _ => Difficulty.Normal,
        };
        foreach (ComboBoxItem it in diffBox.Items)
            if ((string)it.Tag == _settings.Difficulty) { diffBox.SelectedItem = it; break; }
        if (_settings.Board != null) _monitor.Board.Apply(_settings.Board);
        SelectAmp(_settings.AmpPreset);
        boardView.Edited += BoardEdited;
        boardView.PresetChosen += ApplyBoardPreset;
        boardView.DemoToggled += ToggleDemo;
        lessonView.ToneChosen += ApplyBoardPreset;
        _input.BlockAvailable += (buf, n) => _monitor.Feed(buf, n);
        foreach (ComboBoxItem it in targetBox.Items)
            if ((string)it.Tag == _settings.Target) { targetBox.SelectedItem = it; break; }
        scaleCheck.IsChecked = _settings.ShowScale;
        pitchBox.ItemsSource = Enumerable.Range(-6, 13).Reverse().Select(k => new Choice<int>(k, $"{k:+0;-0;±0}")).ToList();
        SelectShift(0);
        InitGuideBoxes();

        lessonView.Start += async (l, bpm) => await StartLessonAsync(l, bpm);
        lessonView.GoalChanged += SaveProgress;
        // 初めての人はレッスンから。以後は前回の画面
        SetMode(Progress.Exists ? _settings.Mode : "lesson");
        RefreshDevices();
        RefreshSongs(keepSelection: false);

        CompositionTarget.Rendering += OnTick;
        PreviewKeyDown += OnKey;
        Closing += (_, _) =>
        {
            SaveSettings();
            SaveProgress();
            _monitor.Dispose();
            _input.Dispose();
            _player.Dispose();
        };
    }

    // ---------------------------------------------------------------- 曲の管理

    void RefreshSongs(bool keepSelection)
    {
        string? prev = keepSelection ? _songName : null;
        var items = Directory.EnumerateFiles(ProjectPaths.Songs)
            .Where(p => AudioExts.Contains(Path.GetExtension(p).ToLowerInvariant()))
            .OrderBy(p => p)
            .Select(p => new SongItem(Path.GetFileName(p), ProjectPaths.IsAnalyzed(Path.GetFileName(p))))
            .ToList();
        songBox.ItemsSource = items;
        var pick = items.FirstOrDefault(s => s.Name == prev)
                ?? items.FirstOrDefault(s => s.Name == _settings.LastSong)
                ?? items.FirstOrDefault(s => s.Analyzed)
                ?? items.FirstOrDefault();
        if (pick != null) songBox.SelectedItem = pick;
        else Status($"曲 0 件(songs/ に mp3/wav を置いて ↻ で再読込)");
    }

    async void SongBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (songBox.SelectedItem is SongItem item && item.Name != _songName)
            await SelectSongAsync(item.Name);
    }

    async Task SelectSongAsync(string name)
    {
        if (!_analyzing) analyzeMsg.Text = "";
        _songName = name;
        _lesson = null;
        _settings.LastSong = name;
        _analysis = _analysisFull = null;
        _session = null;
        exportBtn.IsEnabled = false;
        SelectShift(_settings.Transpose.GetValueOrDefault(name));
        pitchBox.IsEnabled = true;
        _loopA = _loopB = null;
        loopText.Text = "";
        resultOverlay.Visibility = Visibility.Collapsed;
        analyzeBtn.IsEnabled = true;
        UpdateScoreUI();

        try
        {
            // デコーダー/出力デバイスの初期化は UI(STA)スレッドを避ける
            string path = Path.Combine(ProjectPaths.Songs, name);
            int pitch = _shift;
            await Task.Run(() => { _player.PitchSemitones = pitch; _player.Load(path); });
            if (_songName != name) return;   // 読み込み中に別の曲が選ばれた
            seekSlider.Maximum = Math.Max(1, _player.Duration);
            playBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            playBtn.IsEnabled = false;
            Status($"音源の読み込みに失敗: {ex.Message}", error: true);
            return;
        }

        if (ProjectPaths.IsAnalyzed(name)) LoadResult(name);
        else Status($"「{name}」は未解析です。「解析」を押してください。");
    }

    void LoadResult(string name)
    {
        try
        {
            _analysisFull = AnalysisResult.FromJson(
                File.ReadAllText(ProjectPaths.CachePathFor(name)));
            ApplyDifficulty();
            exportBtn.IsEnabled = true;
            if (_analysisFull.IsOutdated)
            {
                Status("以前のバージョンで解析した譜面です。「解析」を押し直すと、音の拾い方・コード・調の精度が上がります。");
                return;
            }
            Status($"解析済み: テンポ {_analysisFull.Tempo} BPM / 調 {TabWriter.KeyText(_analysis!)} / " +
                   $"コード {_analysis!.Chords.Count} 区間 / ノート {_analysis.Notes.Count} 個" +
                   $"({DiffLabel()})" +
                   (Math.Abs(_analysisFull.TuningCents) >= 15
                       ? $" ⚠ 音源のチューニングが {_analysisFull.TuningCents:+0;-0} セントずれています" : ""));
        }
        catch (Exception ex)
        {
            Status($"解析結果の読込失敗: {ex.Message}", error: true);
        }
    }

    void ApplyDifficulty()
    {
        if (_analysisFull == null) return;
        // 移調は最後。間引いた後の運指を「元の形」として横にずらす
        _analysis = Transposer.Apply(DifficultyFilter.Apply(_analysisFull, _difficulty), _shift);
        _session = new GameSession(_analysis, _difficulty);
        _lastChordKey = "?";
        UpdateScoreUI();
    }

    string DiffLabel() => _difficulty switch
    {
        Difficulty.Easy => "優しい",
        Difficulty.Hard => "難しい",
        _ => "普通",
    };

    void DiffBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || diffBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _settings.Difficulty = tag;
        _difficulty = tag switch
        {
            "easy" => Difficulty.Easy,
            "hard" => Difficulty.Hard,
            _ => Difficulty.Normal,
        };
        if (_analysisFull != null)
        {
            ApplyDifficulty();
            Status($"難易度: {DiffLabel()}(コード {_analysis!.Chords.Count} 区間 / " +
                   $"ノート {_analysis.Notes.Count} 個)");
        }
    }

    async void AnalyzeBtn_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync();

    async Task AnalyzeAsync()
    {
        if (_songName is not string name || _analyzing) return;
        _analyzing = true;
        analyzeBtn.IsEnabled = openBtn.IsEnabled = false;
        analyzeProgress.Visibility = Visibility.Visible;
        var target = Enum.Parse<TranscribeTarget>(_settings.Target);
        try
        {
            var progress = new Progress<(double Ratio, string Msg)>(p =>
            {
                if (!_analyzing) return;
                analyzeProgress.Value = p.Ratio;
                analyzeMsg.Text = p.Msg;
            });
            await Task.Run(() => SongAnalyzer.AnalyzeCached(name,
                (r, m) => ((IProgress<(double, string)>)progress).Report((r, m)),
                force: ProjectPaths.IsAnalyzed(name), target));
            if (_songName == name) LoadResult(name);
            RefreshSongs(keepSelection: true);
        }
        catch (Exception ex)
        {
            Status($"解析失敗: {ex.Message}", error: true);
        }
        finally
        {
            _analyzing = false;
            analyzeBtn.IsEnabled = openBtn.IsEnabled = true;
            analyzeProgress.Visibility = Visibility.Collapsed;
            analyzeMsg.Text = "";
        }
    }

    void TargetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || targetBox.SelectedItem is not ComboBoxItem { Tag: string tag } || tag == _settings.Target) return;
        _settings.Target = tag;
        if (_analysisFull is { IsExercise: false }) Status("「解析」を押すと、選んだ起こし方で TAB を作り直します。");
    }

    // ---------------------------------------------------------------- 音源の取り込み

    async void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "TAB に起こす音源を選ぶ",
            Filter = "音源|" + string.Join(";", AudioExts.Select(x => "*" + x)) + "|すべてのファイル|*.*",
        };
        if (dlg.ShowDialog(this) == true) await ImportAsync(dlg.FileName);
    }

    static string? DroppedAudio(DragEventArgs e) =>
        (e.Data.GetData(DataFormats.FileDrop) as string[])?
            .FirstOrDefault(p => AudioExts.Contains(Path.GetExtension(p).ToLowerInvariant()));

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_analyzing && DroppedAudio(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_analyzing && DroppedAudio(e) is string path) await ImportAsync(path);
    }

    /// <summary>songs/ へコピーして選択し、そのまま解析まで行う。元のファイルには触れない。</summary>
    async Task ImportAsync(string source)
    {
        try
        {
            Status($"「{Path.GetFileName(source)}」を取り込み中…");
            string name = await Task.Run(() => SongLibrary.Import(source));
            RefreshSongs(keepSelection: true);
            if (songBox.Items.Cast<SongItem>().FirstOrDefault(s => s.Name == name) is not { } item)
            {
                Status($"取り込んだ「{name}」は対応していない形式です", error: true);
                return;
            }
            // 選択イベントに任せると完了を待てないので、先に読み込んでから選択を合わせる
            await SelectSongAsync(name);
            songBox.SelectedItem = item;
            if (playBtn.IsEnabled && !ProjectPaths.IsAnalyzed(name)) await AnalyzeAsync();
        }
        catch (Exception ex)
        {
            Status($"取り込みに失敗: {ex.Message}", error: true);
        }
    }

    void ExportBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_analysis is not { } a) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "TAB を保存",
            Filter = "テキスト|*.txt",
            FileName = Path.GetFileNameWithoutExtension(_songName) + (_shift != 0 ? $" ({_shift:+0;-0})" : "") + " TAB.txt",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, TabWriter.Write(a));
            Status($"TAB を保存しました: {dlg.FileName}(等幅フォントで開いてください)");
        }
        catch (Exception ex)
        {
            Status($"TAB の保存に失敗: {ex.Message}", error: true);
        }
    }

    // ---------------------------------------------------------------- 移調・スケール表示

    void SelectShift(int k)
    {
        _shift = Math.Clamp(k, -6, 6);
        pitchBox.SelectedItem = pitchBox.Items.Cast<Choice<int>>().First(c => c.Value == _shift);
    }

    async void PitchBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (pitchBox.SelectedItem is not Choice<int> c || c.Value == _shift) return;
        _shift = c.Value;
        if (_songName is string name)
        {
            if (_shift == 0) _settings.Transpose.Remove(name);
            else _settings.Transpose[name] = _shift;
        }
        ApplyDifficulty();
        if (_analysis != null)
            Status($"移調 {_shift:+0;-0;±0}: 調 {TabWriter.KeyText(_analysis)}(曲の音も一緒に変わります)");
        int pitch = _shift;
        try { await Task.Run(() => _player.PitchSemitones = pitch); }
        catch (Exception ex) { Status($"移調に失敗: {ex.Message}", error: true); }
    }

    void ScaleCheck_Click(object sender, RoutedEventArgs e) =>
        _settings.ShowScale = scaleCheck.IsChecked == true;

    async void DemoBtn_Click(object sender, RoutedEventArgs e)
    {
        demoBtn.IsEnabled = false;
        try
        {
            await Task.Run(DemoSong.Create);
            RefreshSongs(keepSelection: true);
            Status($"デモ曲を生成しました: {DemoSong.FileName}(進行 C→G→Am→F ×2)");
        }
        finally
        {
            demoBtn.IsEnabled = true;
        }
    }

    void ReloadBtn_Click(object sender, RoutedEventArgs e) => RefreshSongs(keepSelection: true);

    // ---------------------------------------------------------------- 練習ガイド

    void InitGuideBoxes()
    {
        guideKeyBox.ItemsSource = Enumerable.Range(0, 12)
            .Select(k => new Choice<int>(k, new MusicKey(k, false).Spell(k))).ToList();
        guideKeyBox.SelectedIndex = MusicKey.Mod12(_settings.GuideTonic);
        guideFormBox.ItemsSource = Enum.GetValues<FretForm>().Select(f => new Choice<FretForm>(f, ScaleForms.Name(f))).ToList();
        guideFormBox.SelectedIndex = Enum.TryParse<FretForm>(_settings.GuideForm, out var form) ? (int)form : 1;
        guidePatternBox.ItemsSource = Enum.GetValues<ScalePattern>().Select(p => new Choice<ScalePattern>(p, ScaleForms.Name(p))).ToList();
        guidePatternBox.SelectedIndex = Enum.TryParse<ScalePattern>(_settings.GuidePattern, out var pat) ? (int)pat : 0;
        guideBox.ItemsSource = PracticeExercises.All;
        guideBox.SelectedItem = PracticeExercises.All.FirstOrDefault(d => d.Id == _settings.GuideId) ?? PracticeExercises.All[0];
    }

    void GuideBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (guideBox.SelectedItem is not ExerciseDef def) return;
        guideKeyPanel.Visibility = def.UsesKey ? Visibility.Visible : Visibility.Collapsed;
        guideFormPanel.Visibility = def.Scale != null ? Visibility.Visible : Visibility.Collapsed;
        guideDesc.Text = def.Desc;
    }

    async void GuideStartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (guideBox.SelectedItem is not ExerciseDef def) return;
        int bpm = int.Parse((string)((ComboBoxItem)guideBpmBox.SelectedItem).Content);
        var opt = new ExerciseOptions(bpm, ((Choice<int>)guideKeyBox.SelectedItem).Value,
            ((Choice<FretForm>)guideFormBox.SelectedItem).Value,
            ((Choice<ScalePattern>)guidePatternBox.SelectedItem).Value);
        (_settings.GuideId, _settings.GuideTonic) = (def.Id, opt.Tonic);
        (_settings.GuideForm, _settings.GuidePattern) = (opt.Form.ToString(), opt.Pattern.ToString());
        string key = def.Scale != null ? $"guide {def.Id} {opt.Tonic} {opt.Form} {opt.Pattern} {bpm}"
                   : def.UsesKey ? $"guide {def.Id} {opt.Tonic} {bpm}"
                   : $"guide {def.Id} {bpm}";
        await StartExerciseAsync(() => PracticeExercises.Generate(def, opt), key, def.Kind == ExerciseKind.Chord, null, bpm, def.Desc);
    }

    // ---------------------------------------------------------------- レッスン

    async Task StartLessonAsync(Lesson l, int bpm)
    {
        if (!_input.Running) await StartInputAsync();   // 初心者が「入力開始」を忘れても採点されるように
        await StartExerciseAsync(() => LessonBuilder.Build(l, bpm), $"lesson {l.Id} {bpm}", l.IsChordLesson, l, bpm, l.Goal);
    }

    bool _starting;

    /// <summary>その場で作る譜面(練習メニュー・レッスン)を読み込んで再生を始める。</summary>
    async Task StartExerciseAsync(Func<(AnalysisResult Result, string WavPath)> generate, string key, bool chord,
                                  Lesson? lesson, int bpm, string desc)
    {
        if (_starting) return;
        _starting = true;
        guideStartBtn.IsEnabled = false;
        try
        {
            var (result, wavPath) = await Task.Run(() =>
            {
                _player.Unload();   // 同じメニューの wav を再生中だと上書きできない
                return generate();
            });
            songBox.SelectedIndex = -1;      // 曲選択を解除
            _songName = key;
            (_lesson, _lessonBpm) = (lesson, bpm);
            SelectShift(0);                  // キーはメニュー側で選ぶ
            pitchBox.IsEnabled = false;
            _analysisFull = result;
            ApplyDifficulty();
            _loopA = _loopB = null;
            loopText.Text = "";
            resultOverlay.Visibility = Visibility.Collapsed;
            analyzeBtn.IsEnabled = false;

            exportBtn.IsEnabled = !result.Notes.Any(n => n.TimingOnly);
            await Task.Run(() => { _player.PitchSemitones = 0; _player.Load(wavPath); });
            seekSlider.Maximum = Math.Max(1, _player.Duration);
            playBtn.IsEnabled = true;

            SetMode(chord ? "chord" : "melody");
            Status($"{result.File}({bpm} BPM): {desc}。最初の1小節はカウントです" +
                   (_input.Running ? "" : "(「入力開始」を押すと採点されます)"));
            _player.Seek(0);
            _session?.ResetAll();
            _player.Play();
        }
        catch (Exception ex)
        {
            Status($"練習の準備に失敗: {ex.Message}", error: true);
        }
        finally
        {
            guideStartBtn.IsEnabled = true;
            _starting = false;
        }
    }

    void SaveProgress()
    {
        _progress.AddTime(_practiced, DateOnly.FromDateTime(DateTime.Now));
        if (_practiced >= 1) _practiced = 0;
        try { _progress.Save(); }
        catch (Exception ex) { Status($"学習の記録を保存できませんでした: {ex.Message}", error: true); }
    }

    /// <summary>レッスンの結果を記録し、リザルトに星と次の一手を出す。</summary>
    void ShowLessonResult(GameSession s, Lesson l)
    {
        var (accuracy, coverage) = s.LessonScore(l.IsChordLesson);
        int bpm = (int)Math.Round(_lessonBpm * _player.Rate);
        bool complete = coverage >= 0.9;
        int stars = complete ? _progress.Record(l, accuracy, bpm, DateOnly.FromDateTime(DateTime.Now)) : 0;
        resultTitle.Text = l.Title;
        resultStars.Text = Controls.LessonView.Stars(stars);
        resultStars.Visibility = Visibility.Visible;
        resultScore.Text = !complete ? "途中まで" : stars > 0 ? "合格!" : accuracy >= 0.5 ? "あと少し" : "ゆっくりから";
        var tech = s.Tech.Count(t => t.Done);
        resultDetail.Text =
            $"精度 {accuracy * 100:F0}%({bpm} BPM)" + (complete ? stars == 0 ? " ・ 70% で合格" : "" : " ・ 最初から通すと記録されます") +
            $"\nPERFECT {s.Perfects} / GOOD {s.Hits - s.Perfects} / MISS {s.Misses}" +
            (tech > 0 ? $"\n奏法の成功 {s.Tech.Count(t => t.Ok)} / {tech}" : "");

        var next = _progress.Next();
        lessonNextBtn.Visibility = stars > 0 && next != null ? Visibility.Visible : Visibility.Collapsed;
        lessonNextBtn.Content = $"次へ: {next?.Title}";
        _againBpm = stars > 0 ? Math.Max(_lessonBpm, _progress.SuggestBpm(l)) : complete ? Math.Max(40, _lessonBpm - 10) : _lessonBpm;
        lessonAgainBtn.Visibility = Visibility.Visible;
        lessonAgainBtn.Content = _againBpm > _lessonBpm ? $"速くする({_againBpm} BPM)"
                               : _againBpm < _lessonBpm ? $"ゆっくり({_againBpm} BPM)" : "もう一度";
    }

    int _againBpm;

    void LessonNextBtn_Click(object sender, RoutedEventArgs e)
    {
        resultOverlay.Visibility = Visibility.Collapsed;
        SetMode("lesson");   // 次のレッスンの解説を開く
    }

    async void LessonAgainBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is { } l) await StartLessonAsync(l, _againBpm);
    }

    // ---------------------------------------------------------------- 入力

    void RefreshDevices()
    {
        var items = new List<DeviceItem> { new(null, "既定のデバイス") };
        try
        {
            foreach (var (id, name) in InputEngine.Devices())
                items.Add(new DeviceItem(id,
                    name.Contains("IXO", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Steinberg", StringComparison.OrdinalIgnoreCase)
                        ? "🎸 " + name : name));
        }
        catch { }
        deviceBox.ItemsSource = items;
        deviceBox.SelectedItem =
            items.FirstOrDefault(d => d.Id != null && d.Id == _settings.DeviceId)
            ?? items.FirstOrDefault(d => d.Name.StartsWith("🎸"))
            ?? items[0];

        // 再生デバイス
        var outs = new List<DeviceItem> { new(null, "既定のデバイス") };
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(
                NAudio.CoreAudioApi.DataFlow.Render,
                NAudio.CoreAudioApi.DeviceState.Active))
                outs.Add(new DeviceItem(d.ID, d.FriendlyName));
        }
        catch { }
        outBox.ItemsSource = outs;
        outBox.SelectedItem =
            outs.FirstOrDefault(d => d.Id != null && d.Id == _settings.OutputDeviceId)
            ?? outs[0];
    }

    async void OutBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (outBox.SelectedItem is not DeviceItem d) return;
        if (d.Id == _settings.OutputDeviceId && !_player.Loaded) return;
        _settings.OutputDeviceId = d.Id;
        if (_monitor.Running)
        {
            bool demo = _monitor.Demo;
            _monitor.Stop();
            if (demo) ToggleDemo(true);
            else ApplyAmp();   // 新しい出力デバイスでモニターを張り直す
        }
        try
        {
            await Task.Run(() => _player.SetOutputDevice(d.Id));
            if (_player.Loaded)
            {
                if (_player.OutputFellBack)
                {
                    Status($"「{d.Name}」を開けなかったため既定のデバイスで再生します", error: true);
                    WarnDuplexIfNeeded();
                }
                else
                {
                    Status($"出力: {_player.OutputInfo}");
                    WarnDuplexIfNeeded();   // まだ失敗していなくても不一致なら先に知らせる
                }
            }
        }
        catch (Exception ex)
        {
            Status($"出力デバイス切替に失敗: {ex.Message}", error: true);
        }
    }

    // ---------------------------------------------------------------- アンプシミュ

    void AmpBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || ampBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _settings.AmpPreset = tag;
        ApplyAmp();
        if (_mode == "board") boardView.Show(_monitor.Board, _settings.BoardPreset);
    }

    void SelectAmp(string tag) =>
        ampBox.SelectedItem = ampBox.Items.OfType<ComboBoxItem>().FirstOrDefault(it => (string)it.Tag == tag) ?? ampBox.Items[0];

    // ---------------------------------------------------------------- エフェクター

    void BoardEdited(Pedal? turnedOn)
    {
        if (_settings.BoardPreset != "")
        {
            // おすすめの音を触ったら、そこから先は自分の設定として扱う
            _settings.BoardPreset = "";
            boardView.Label("");
        }
        if (turnedOn != null && _settings.AmpPreset == "off") SelectAmp("clean");   // アンプを通さない歪みは耳に痛い
        else ApplyAmp();
    }

    void ApplyBoardPreset(string id)
    {
        if (_settings.BoardPreset == "")
        {
            if (id == "") return;
            (_settings.MyBoard, _settings.MyBoardAmp) = (_monitor.Board.Capture(), _settings.AmpPreset);
        }
        _settings.BoardPreset = id;
        double input = _monitor.Board.InputDb;      // 入力の大きさは機材しだいなので、音色と一緒には変えない
        string amp = _settings.MyBoardAmp;
        if (id == "") _monitor.Board.Apply(_settings.MyBoard ?? new BoardState());
        else
        {
            var p = PedalBoard.Presets.First(p => p.Id == id);
            _monitor.Board.Apply(p);
            amp = p.Amp.ToString().ToLowerInvariant();
        }
        _monitor.Board.SetInput(input);
        if (_settings.AmpPreset == amp) ApplyAmp();
        else SelectAmp(amp);
        boardView.Show(_monitor.Board, id);
    }

    void ToggleDemo(bool on)
    {
        try
        {
            if (on)
            {
                _player.Pause();
                _monitor.DemoVolume = (float)volSlider.Value;
                _monitor.StartDemo(_settings.OutputDeviceId);
                Status($"試聴中 → {_monitor.Info}。つまみを回すと、その場で音が変わります");
            }
            else if (_monitor.Demo)
            {
                _monitor.Stop();
                Status("試聴を止めました");
                if (_input.Running) ApplyAmp();
            }
        }
        catch (Exception ex)
        {
            Status($"試聴の音を出せませんでした: {ex.Message}", error: true);
        }
        boardView.DemoOn = _monitor.Demo;
    }

    void ApplyAmp()
    {
        var preset = _settings.AmpPreset switch
        {
            "clean" => AmpPreset.Clean,
            "crunch" => AmpPreset.Crunch,
            "metal" => AmpPreset.Metal,
            "lead" => AmpPreset.Lead,
            _ => AmpPreset.Off,
        };
        _monitor.Preset = preset;
        if (_monitor.Demo) return;
        if (preset == AmpPreset.Off && !_monitor.Board.AnyPedalOn)
        {
            _monitor.Stop();
            return;
        }
        if (!_input.Running)
        {
            Status("アンプとエフェクターは「入力開始」後に音が出ます(設定は記憶されます)");
            return;
        }
        if (!_monitor.Running)
        {
            try
            {
                _monitor.Start(_input.SampleRate, _settings.OutputDeviceId);
            }
            catch (Exception ex)
            {
                Status($"アンプ出力を開けませんでした: {ex.Message}", error: true);
                return;
            }
        }
        Status($"アンプ: {((ComboBoxItem)ampBox.SelectedItem).Content} → {_monitor.Info}" +
               "(遅延が気になる場合は IXO12 のダイレクトモニタ+アンプ・エフェクターオフで)");
    }

    /// <summary>
    /// 入力と出力が同じインターフェース(IXO12 等)でサンプルレート不一致なら、
    /// 原因と直し方を案内する。1回のみ表示(同じ組み合わせでは繰り返さない)。
    /// </summary>
    string _lastDuplexWarnKey = "";

    bool WarnDuplexIfNeeded()
    {
        var mm = DuplexGuard.CheckMismatch(_settings.DeviceId, _settings.OutputDeviceId);
        if (mm == null) return false;
        string key = $"{mm.InRate}|{mm.OutRate}|{mm.Physical}";
        if (key == _lastDuplexWarnKey) return true;
        _lastDuplexWarnKey = key;
        var msg =
            $"入力と出力が同じデバイス({mm.Physical})ですが、\n" +
            $"サンプルレートが一致していないため同時には使えません:\n\n" +
            $"    入力: {mm.InName} = {mm.InRate} Hz\n" +
            $"    出力: {mm.OutName} = {mm.OutRate} Hz\n\n" +
            $"対処(どちらか):\n" +
            $"  A. Windows のサウンド設定で両方を同じレート(例: 44100 Hz)に揃える\n" +
            $"      → {mm.Physical} だけでギター入力と曲の再生が同時にできる\n" +
            $"  B. 出力を別のデバイス(PCスピーカー等)にする\n\n" +
            $"サウンドのコントロールパネルを開きますか?\n" +
            $"(録音/再生タブ → デバイス → プロパティ → 詳細 → 既定の形式)";
        if (MessageBox.Show(msg, "入出力レートの不一致", MessageBoxButton.YesNo,
                MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("control.exe", "mmsys.cpl")
                    { UseShellExecute = true });
            }
            catch { }
        }
        return true;
    }

    async void DeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (deviceBox.SelectedItem is not DeviceItem d) return;
        _settings.DeviceId = d.Id;
        WarnDuplexIfNeeded();
        if (_input.Running)
        {
            try
            {
                await Task.Run(() => _input.Start(d.Id));
                Status($"入力中: {_input.DeviceName}({_input.ModeInfo})");
            }
            catch (Exception ex)
            {
                Status($"入力デバイス切替に失敗: {ex.Message}", error: true);
            }
        }
    }

    async void InputBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_input.Running)
        {
            if (!_monitor.Demo) _monitor.Stop();
            _input.Stop();
            inputBtn.Content = "入力開始";
            inputBtn.ClearValue(BackgroundProperty);
            Status("入力を停止しました");
            return;
        }
        await StartInputAsync();
    }

    async Task StartInputAsync()
    {
        inputBtn.IsEnabled = false;
        try
        {
            var d = deviceBox.SelectedItem as DeviceItem;
            // UI(STA)スレッドを避けてバックグラウンドで初期化(CLI 診断と同条件)
            await Task.Run(() => _input.Start(d?.Id));
            inputBtn.Content = "入力停止";
            inputBtn.Background = Controls.Palette.Ng;
            Status($"入力中: {_input.DeviceName}({_input.ModeInfo}・AGC/エコキャンなし)");
            ApplyAmp();
        }
        catch (Exception ex)
        {
            Status($"入力開始に失敗: {ex.Message}", error: true);
            WarnDuplexIfNeeded();   // IXO12 入出力のレート不一致が原因なら案内を出す
        }
        finally
        {
            inputBtn.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- モード

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_modeGuard) return;
        SetMode(ReferenceEquals(sender, modeLesson) ? "lesson"
              : ReferenceEquals(sender, modeBoard) ? "board"
              : ReferenceEquals(sender, modeChord) ? "chord"
              : ReferenceEquals(sender, modeTuner) ? "tuner" : "melody");
    }

    void SetMode(string mode)
    {
        _modeGuard = true;
        _mode = mode;
        _settings.Mode = mode;
        modeLesson.IsChecked = mode == "lesson";
        modeMelody.IsChecked = mode == "melody";
        modeChord.IsChecked = mode == "chord";
        modeBoard.IsChecked = mode == "board";
        modeTuner.IsChecked = mode == "tuner";
        gameArea.Visibility = mode is "tuner" or "lesson" or "board" ? Visibility.Collapsed : Visibility.Visible;
        guideBar.Visibility = mode is "lesson" or "board" ? Visibility.Collapsed : Visibility.Visible;
        lessonView.Visibility = mode == "lesson" ? Visibility.Visible : Visibility.Collapsed;
        boardView.Visibility = mode == "board" ? Visibility.Visible : Visibility.Collapsed;
        if (mode == "board") boardView.Show(_monitor.Board, _settings.BoardPreset);
        else if (_monitor.Demo) ToggleDemo(false);
        if (mode == "lesson")
        {
            _player.Pause();
            // 合格したら次のレッスン、まだなら今のレッスンを開いておく
            lessonView.Show(_progress, _lesson is { } l && !_progress.Passed(l) ? l : null);
        }
        tunerArea.Visibility = mode == "tuner" ? Visibility.Visible : Visibility.Collapsed;
        if (mode != "tuner") StopStringCheck(false);
        _session?.ResetAll();
        resultOverlay.Visibility = Visibility.Collapsed;
        _lastChordKey = "?";
        _modeGuard = false;
    }

    // ---------------------------------------------------------------- 弦ごとチェック

    int _checkIdx = -1;
    double _checkHoldMs;
    readonly bool[] _checkDone = new bool[6];
    long _lastTickMs = Environment.TickCount64;
    long _lastOnsetSeen = -1;
    long _lastStrumSeen = -1;
    readonly List<double> _f0Hist = [];

    static readonly string[] StringLabels =
        ["6弦 E2", "5弦 A2", "4弦 D3", "3弦 G3", "2弦 B3", "1弦 E4"];

    void StringCheckBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_checkIdx >= 0)
        {
            StopStringCheck(false);
            return;
        }
        Array.Clear(_checkDone);
        _checkIdx = 0;
        _checkHoldMs = 0;
        stringCheckBtn.Content = "チェック中止";
        stringCheckText.Text = _input.Running
            ? $"{StringLabels[0]} を単音で鳴らして 0.5秒キープ"
            : "先に「入力開始」を押してください";
    }

    void StopStringCheck(bool completed)
    {
        _checkIdx = -1;
        _checkHoldMs = 0;
        if (stringCheckBtn != null)
        {
            stringCheckBtn.Content = "弦ごとにチェック開始";
            stringCheckText.Text = completed ? "全弦チェック完了!チューニングOK 🎸" : "";
        }
    }

    /// <summary>
    /// チューナーの弦ごとチェックを1フレームぶん進める。
    /// 倍音の影響でオクターブは揺れるため、判定は音名(ピッチクラス)一致で行う。
    /// </summary>
    void TickStringCheck(bool fresh, double detMidiF, double dt)
    {
        if (_checkIdx < 0 || !_input.Running) return;
        int expected = MusicNames.OpenStrings[_checkIdx];
        if (fresh)
        {
            double d12 = ((detMidiF - expected) % 12 + 12) % 12;
            double pcDist = Math.Min(d12, 12 - d12);
            if (pcDist < 0.5)   // 音名一致ならオクターブ不問
            {
                _checkHoldMs += dt;
                bool octaveOff = Math.Abs(detMidiF - expected) > 6;
                stringCheckText.Text = $"{StringLabels[_checkIdx]} を確認中…" +
                    (octaveOff ? "(オクターブ違いに反応中ですが音名OK)" : "");
            }
            else
            {
                _checkHoldMs = Math.Max(0, _checkHoldMs - dt * 0.5);
                stringCheckText.Text =
                    $"{StringLabels[_checkIdx]} を単音で鳴らしてください" +
                    $"(検出: {MusicNames.NoteName((int)Math.Round(detMidiF))})";
            }
        }
        if (_checkHoldMs >= 500)
        {
            _checkDone[_checkIdx] = true;
            _checkHoldMs = 0;
            _checkIdx++;
            if (_checkIdx > 5) StopStringCheck(completed: true);
            else stringCheckText.Text = $"OK!次は {StringLabels[_checkIdx]}";
        }
    }

    // ---------------------------------------------------------------- 毎フレーム

    void OnTick(object? sender, EventArgs e)
    {
        var det = _input.Latest;
        bool fresh = _input.Running && det.F0 > 0 &&
                     Environment.TickCount64 - det.AtMs < 200;
        levelBar.Value = Math.Min(1, det.Rms * 9);

        double detMidiF = fresh ? MusicNames.HzToMidi(det.F0) : 0;

        // 表示用は直近3回の中央値でオクターブ揺れ・チラつきを抑える(判定は生値)
        if (fresh)
        {
            _f0Hist.Add(det.F0);
            if (_f0Hist.Count > 3) _f0Hist.RemoveAt(0);
        }
        else
        {
            _f0Hist.Clear();
        }
        double f0Disp = fresh ? _f0Hist.OrderBy(x => x).ElementAt(_f0Hist.Count / 2) : 0;
        double dispMidiF = fresh ? MusicNames.HzToMidi(f0Disp) : 0;

        if (fresh)
        {
            int mi = (int)Math.Round(dispMidiF);
            double cents = (dispMidiF - mi) * 100;
            pitchText.Text = _analysis?.KeyAt(_player.Position)?.SpellNote(mi) ?? MusicNames.NoteName(mi);
            centsText.Text = $"{(cents >= 0 ? "+" : "")}{cents:F0} cent";
            hzText.Text = $"{f0Disp:F1} Hz";
        }
        else
        {
            pitchText.Text = "—";
            centsText.Text = "";
            hzText.Text = "";
        }

        long nowMs = Environment.TickCount64;
        double dt = Math.Clamp(nowMs - _lastTickMs, 0, 100);
        _lastTickMs = nowMs;

        if (_mode == "tuner")
        {
            TickStringCheck(fresh, dispMidiF, dt);
            tuner.F0 = f0Disp;
            tuner.Running = _input.Running;
            tuner.CheckIndex = _checkIdx;
            tuner.CheckDone = _checkDone;
            tuner.CheckProgress = _checkHoldMs / 500.0;
            tuner.InvalidateVisual();
            return;
        }

        if (_mode == "lesson") return;

        double t = _player.Loaded ? _player.Position : 0;
        if (_player.IsPlaying && _input.Running && _mode != "board") _practiced += dt / 1000;

        // A-B ループ
        if (_loopB is double lb && _player.IsPlaying && t >= lb)
        {
            SeekTo(_loopA ?? 0);
            return;
        }

        // エフェクター画面では曲を流したまま弾ける(採点はしない)
        if (_mode == "board")
        {
            boardView.Tick(_monitor.Running);
            return;
        }

        // 判定(タイミング=アタック時刻、音程=その瞬間の検出音)
        if (_session != null && _player.IsPlaying && _input.Running)
        {
            double jt = t - _latency;
            if (_mode == "melody")
            {
                double? newOnset = null;
                long om = _input.LastOnsetMs;
                if (om > _lastOnsetSeen)
                {
                    _lastOnsetSeen = om;
                    // アタックの実時刻 → 補正済み曲時間に変換(変速中はレート換算)
                    newOnset = jt - (nowMs - om) / 1000.0 * _player.Rate;
                }
                double? newStrum = null;
                long sm = _input.LastStrumMs;
                if (sm > _lastStrumSeen)
                {
                    _lastStrumSeen = sm;
                    newStrum = jt - (nowMs - sm) / 1000.0 * _player.Rate;
                }
                _session.JudgeMelody(jt, fresh ? detMidiF : null, newOnset, newStrum, _input.LastOnsetPicked);
            }
            else
            {
                _session.JudgeChord(jt,
                    () => LiveChroma.Compute(_input.GetRecent(LiveChroma.FrameSize), _input.SampleRate),
                    det.Rms);
            }
        }
        UpdateScoreUI();

        // トランスポート表示
        if (!seekSlider.IsMouseCaptureWithin)
        {
            _seekGuard = true;
            seekSlider.Value = t;
            _seekGuard = false;
        }
        timeText.Text = $"{Fmt(t)} / {Fmt(_player.Duration)}";
        playBtn.Content = _player.IsPlaying ? "⏸ 停止" : "▶ 再生";

        // コードカード(変化時のみ再描画)
        ChordSegment? cur = null, next = null;
        if (_analysis != null)
        {
            foreach (var c in _analysis.Chords)
            {
                if (c.Start <= t && t < c.End) { cur = c; }
                else if (c.Start > t) { next = c; break; }
            }
        }
        keyText.Text = _analysis?.KeyAt(t)?.Label ?? "";
        string key = $"{cur?.Label}|{next?.Label}";
        if (key != _lastChordKey)
        {
            _lastChordKey = key;
            chordNowLabel.Text = cur?.Label ?? "—";
            chordNextLabel.Text = next?.Label ?? "—";
            chordNowDiag.Chord = cur;
            chordNextDiag.Chord = next;
        }

        // キャンバス
        highway.Analysis = _analysis;
        highway.Session = _session;
        highway.CurrentTime = t;
        highway.PxPerSec = zoomSlider.Value;
        highway.ChordMode = _mode == "chord";
        highway.InvalidateVisual();

        fretboard.Analysis = _analysis;
        fretboard.CurrentTime = t;
        fretboard.ChordMode = _mode == "chord";
        fretboard.Session = _session;
        fretboard.ShowScale = scaleCheck.IsChecked == true;
        fretboard.DetectedMidi = dispMidiF;
        fretboard.InvalidateVisual();
    }

    void UpdateScoreUI()
    {
        if (_session is not { } s)
        {
            scoreText.Text = "0";
            comboText.Text = "0";
            accText.Text = "—";
            hitMissText.Text = "0 / 0";
            return;
        }
        scoreText.Text = s.Score.ToString("N0");
        comboText.Text = s.Combo.ToString();
        accText.Text = s.Hits + s.Misses > 0 ? $"{s.Accuracy * 100:F0}%" : "—";
        hitMissText.Text = $"{s.Hits} / {s.Misses}";
    }

    // ---------------------------------------------------------------- トランスポート

    void PlayBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_player.Loaded) return;
        if (_player.IsPlaying)
        {
            _player.Pause();
        }
        else
        {
            if (_player.Position >= _player.Duration - 0.15) SeekTo(0);
            resultOverlay.Visibility = Visibility.Collapsed;
            _player.Play();
        }
    }

    void SeekTo(double t)
    {
        _player.Seek(t);
        if (t < 0.5) _session?.ResetAll();
        else _session?.ResetFrom(t);
        resultOverlay.Visibility = Visibility.Collapsed;
    }

    void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_seekGuard || !_player.Loaded) return;
        if (Math.Abs(e.NewValue - _player.Position) > 0.3)
            SeekTo(e.NewValue);
    }

    void RateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rateBox.SelectedItem is ComboBoxItem { Tag: string tag })
            _player.Rate = double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);
    }

    void LoopABtn_Click(object sender, RoutedEventArgs e)
    {
        _loopA = _player.Position;
        if (_loopB is double b && b <= _loopA) _loopB = null;
        UpdateLoopText();
    }

    void LoopBBtn_Click(object sender, RoutedEventArgs e)
    {
        _loopA ??= 0;
        if (_player.Position > _loopA) _loopB = _player.Position;
        UpdateLoopText();
    }

    void LoopClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _loopA = _loopB = null;
        UpdateLoopText();
    }

    void UpdateLoopText() =>
        loopText.Text = _loopA is double a
            ? $"{Fmt(a)} → {(_loopB is double b ? Fmt(b) : "…")}" : "";

    void LatencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady) return;
        _latency = e.NewValue / 1000.0;
        _settings.LatencyMs = (int)e.NewValue;
        if (latencyText != null) latencyText.Text = $"{(int)e.NewValue}ms";
    }

    void VolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady) return;
        _player.Volume = (float)e.NewValue;
        _settings.Volume = e.NewValue;
        _monitor.DemoVolume = (float)e.NewValue;
    }

    // ---------------------------------------------------------------- リザルト

    void ShowResult()
    {
        if (_session is not { } s || s.ResultShown || s.Hits + s.Misses == 0) return;
        s.ResultShown = true;
        if (_lesson is { } lesson) ShowLessonResult(s, lesson);
        else
        {
            string key = $"{_songName}|{_mode}|{_settings.Difficulty}";
            int best = Math.Max(s.Score, _settings.Bests.GetValueOrDefault(key));
            _settings.Bests[key] = best;
            _settings.Save();
            resultTitle.Text = "リザルト";
            resultScore.Text = s.Score.ToString("N0");
            resultDetail.Text =
                $"精度 {s.Accuracy * 100:F0}%\n" +
                $"PERFECT {s.Perfects} / GOOD {s.Hits - s.Perfects} / MISS {s.Misses}\n" +
                $"最大コンボ {s.MaxCombo}\n" +
                $"自己ベスト {best:N0}";
            resultStars.Visibility = lessonNextBtn.Visibility = lessonAgainBtn.Visibility = Visibility.Collapsed;
        }
        SaveProgress();
        _report = PracticeReport.Create(s, _mode == "chord");
        resultTips.Text = string.Join("\n", _report.Tips.Select(x => "・" + x));
        resultTips.Visibility = _report.Tips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        weakLoopBtn.Visibility = _report.WeakSpan != null ? Visibility.Visible : Visibility.Collapsed;
        resultOverlay.Visibility = Visibility.Visible;
    }

    void WeakLoopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_report?.WeakSpan is not var (start, end) || !_player.Loaded) return;
        (_loopA, _loopB) = (start, end);
        UpdateLoopText();
        SeekTo(start);
        _player.Play();
        Status($"苦手な所をループ中({Fmt(start)}〜{Fmt(end)})。速度を落とすと合わせやすくなります。✕ でループ解除");
    }

    void ResultClose_Click(object sender, RoutedEventArgs e)
    {
        resultOverlay.Visibility = Visibility.Collapsed;
        if (_lesson != null) SetMode("lesson");
    }

    // ---------------------------------------------------------------- その他

    void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || _mode == "lesson") return;
        if (_mode == "board" && Keyboard.FocusedElement is Controls.KnobControl or System.Windows.Controls.Primitives.ButtonBase or Slider) return;
        if (e.Key == Key.Space)
        {
            PlayBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Right)
        {
            double d = e.Key == Key.Left ? -5 : 5;
            SeekTo(Math.Clamp(_player.Position + d, 0, _player.Duration));
            e.Handled = true;
        }
    }

    void SaveSettings()
    {
        _settings.PxPerSec = zoomSlider.Value;
        _settings.Board = _monitor.Board.Capture();
        _settings.Save();
    }

    void Status(string msg, bool error = false)
    {
        statusText.Text = msg;
        statusText.Foreground = error ? Controls.Palette.Ng : Controls.Palette.Dim;
    }

    static string Fmt(double s)
    {
        if (!double.IsFinite(s) || s < 0) s = 0;
        return $"{(int)s / 60}:{(int)s % 60:00}";
    }
}
