using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GuitarTrainer.App.Game;
using GuitarTrainer.Core;
using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;

namespace GuitarTrainer.App;

public partial class MainWindow : Window
{
    static readonly string[] AudioExts = [".mp3", ".wav", ".m4a", ".aac", ".wma", ".aiff", ".aif"];

    readonly InputEngine _input = new();
    readonly Player _player = new();
    readonly MonitorEngine _monitor = new();
    readonly AppSettings _settings = AppSettings.Load();

    AnalysisResult? _analysisFull;   // 解析そのまま
    AnalysisResult? _analysis;       // 難易度フィルタ適用後(画面と判定はこちら)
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

    sealed record SongItem(string Name, bool Analyzed)
    {
        public override string ToString() => (Analyzed ? "✅ " : "🎵 ") + Name;
    }

    sealed record DeviceItem(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    public MainWindow()
    {
        InitializeComponent();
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
        foreach (ComboBoxItem it in ampBox.Items)
            if ((string)it.Tag == _settings.AmpPreset) { ampBox.SelectedItem = it; break; }
        _input.BlockAvailable += (buf, n) => _monitor.Feed(buf, n);
        guideBox.ItemsSource = PracticeExercises.All;
        guideBox.SelectedIndex = 0;

        SetMode(_settings.Mode);
        RefreshDevices();
        RefreshSongs(keepSelection: false);

        CompositionTarget.Rendering += OnTick;
        PreviewKeyDown += OnKey;
        Closing += (_, _) =>
        {
            SaveSettings();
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
        _songName = name;
        _settings.LastSong = name;
        _analysis = null;
        _session = null;
        _loopA = _loopB = null;
        loopText.Text = "";
        resultOverlay.Visibility = Visibility.Collapsed;
        analyzeBtn.IsEnabled = true;
        UpdateScoreUI();

        try
        {
            // デコーダー/出力デバイスの初期化は UI(STA)スレッドを避ける
            string path = Path.Combine(ProjectPaths.Songs, name);
            await Task.Run(() => _player.Load(path));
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
            Status($"解析済み: テンポ {_analysisFull.Tempo} BPM / " +
                   $"コード {_analysis!.Chords.Count} 区間 / ノート {_analysis.Notes.Count} 個" +
                   $"({DiffLabel()})");
        }
        catch (Exception ex)
        {
            Status($"解析結果の読込失敗: {ex.Message}", error: true);
        }
    }

    void ApplyDifficulty()
    {
        if (_analysisFull == null) return;
        _analysis = DifficultyFilter.Apply(_analysisFull, _difficulty);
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
        if (diffBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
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

    async void AnalyzeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_songName is not string name || _analyzing) return;
        _analyzing = true;
        analyzeBtn.IsEnabled = false;
        analyzeProgress.Visibility = Visibility.Visible;
        try
        {
            var progress = new Progress<(double Ratio, string Msg)>(p =>
            {
                analyzeProgress.Value = p.Ratio;
                analyzeMsg.Text = p.Msg;
            });
            await Task.Run(() => SongAnalyzer.AnalyzeCached(name,
                (r, m) => ((IProgress<(double, string)>)progress).Report((r, m)),
                force: ProjectPaths.IsAnalyzed(name)));
            LoadResult(name);
            RefreshSongs(keepSelection: true);
        }
        catch (Exception ex)
        {
            Status($"解析失敗: {ex.Message}", error: true);
        }
        finally
        {
            _analyzing = false;
            analyzeBtn.IsEnabled = true;
            analyzeProgress.Visibility = Visibility.Collapsed;
            analyzeMsg.Text = "";
        }
    }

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

    async void GuideStartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (guideBox.SelectedItem is not ExerciseDef def) return;
        int bpm = int.Parse((string)((ComboBoxItem)guideBpmBox.SelectedItem).Content);
        guideStartBtn.IsEnabled = false;
        try
        {
            var (result, wavPath) = await Task.Run(() => PracticeExercises.Generate(def, bpm));
            songBox.SelectedIndex = -1;      // 曲選択を解除(ガイド練習中)
            _songName = $"guide {def.Id} {bpm}";
            _analysisFull = result;
            ApplyDifficulty();
            _loopA = _loopB = null;
            loopText.Text = "";
            resultOverlay.Visibility = Visibility.Collapsed;
            analyzeBtn.IsEnabled = false;

            await Task.Run(() => _player.Load(wavPath));
            seekSlider.Maximum = Math.Max(1, _player.Duration);
            playBtn.IsEnabled = true;

            SetMode(def.Kind == ExerciseKind.Chord ? "chord" : "melody");
            Status($"{def.Title}({bpm} BPM): {def.Desc}。最初の1小節はカウントです" +
                   (_input.Running ? "" : "(「入力開始」も忘れずに)"));
            _player.Seek(0);
            _session?.ResetAll();
            _player.Play();
        }
        catch (Exception ex)
        {
            Status($"ガイドの生成に失敗: {ex.Message}", error: true);
        }
        finally
        {
            guideStartBtn.IsEnabled = true;
        }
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
            _monitor.Stop();
            ApplyAmp();   // 新しい出力デバイスでモニターを張り直す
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
        if (ampBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _settings.AmpPreset = tag;
        ApplyAmp();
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
        if (preset == AmpPreset.Off)
        {
            _monitor.Stop();
            return;
        }
        if (!_input.Running)
        {
            Status("アンプは「入力開始」後に音が出ます(プリセットは記憶されます)");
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
               "(遅延が気になる場合は IXO12 のダイレクトモニタ+アンプオフで)");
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
            _monitor.Stop();
            _input.Stop();
            inputBtn.Content = "入力開始";
            inputBtn.ClearValue(BackgroundProperty);
            Status("入力を停止しました");
            return;
        }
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
        SetMode(ReferenceEquals(sender, modeChord) ? "chord"
              : ReferenceEquals(sender, modeTuner) ? "tuner" : "melody");
    }

    void SetMode(string mode)
    {
        _modeGuard = true;
        _mode = mode;
        _settings.Mode = mode;
        modeMelody.IsChecked = mode == "melody";
        modeChord.IsChecked = mode == "chord";
        modeTuner.IsChecked = mode == "tuner";
        gameArea.Visibility = mode == "tuner" ? Visibility.Collapsed : Visibility.Visible;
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
            pitchText.Text = MusicNames.NoteName(mi);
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

        double t = _player.Loaded ? _player.Position : 0;

        // A-B ループ
        if (_loopB is double lb && _player.IsPlaying && t >= lb)
        {
            SeekTo(_loopA ?? 0);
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
                _session.JudgeMelody(jt, fresh ? detMidiF : null, newOnset);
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
        _latency = e.NewValue / 1000.0;
        _settings.LatencyMs = (int)e.NewValue;
        if (latencyText != null) latencyText.Text = $"{(int)e.NewValue}ms";
    }

    void VolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _player.Volume = (float)e.NewValue;
        _settings.Volume = e.NewValue;
    }

    // ---------------------------------------------------------------- リザルト

    void ShowResult()
    {
        if (_session is not { } s || s.ResultShown || s.Hits + s.Misses == 0) return;
        s.ResultShown = true;
        string key = $"{_songName}|{_mode}|{_settings.Difficulty}";
        int best = Math.Max(s.Score, _settings.Bests.GetValueOrDefault(key));
        _settings.Bests[key] = best;
        _settings.Save();
        resultScore.Text = s.Score.ToString("N0");
        resultDetail.Text =
            $"精度 {s.Accuracy * 100:F0}%\n" +
            $"PERFECT {s.Perfects} / GOOD {s.Hits - s.Perfects} / MISS {s.Misses}\n" +
            $"最大コンボ {s.MaxCombo}\n" +
            $"自己ベスト {best:N0}";
        resultOverlay.Visibility = Visibility.Visible;
    }

    void ResultClose_Click(object sender, RoutedEventArgs e) =>
        resultOverlay.Visibility = Visibility.Collapsed;

    // ---------------------------------------------------------------- その他

    void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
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
