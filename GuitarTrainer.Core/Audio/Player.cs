using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// 曲の再生(NAudio + WSOLA 変速 + 移調)。出力デバイスは WASAPI から選択でき、
/// 失敗時は既定デバイス(WinMM)へフォールバックする。
///
/// ロック規約(フリーズ防止):
///   _sync    … ライフサイクル(Load/Seek/Play/出力切替)。UI 系スレッドのみが取る
///   _mapLock … 位置対応表のみのリーフロック。保持中に他のロックを取らない
///   WSOLA の PositionMap は WSOLA 内部ロックの外で発火される(WsolaSampleProvider 参照)
/// </summary>
public sealed class Player : IDisposable
{
    AudioFileReader? _reader;
    WsolaSampleProvider? _wsola;
    PitchShiftProvider? _shift;
    int _pitch;
    IWavePlayer? _out;
    readonly object _sync = new();
    readonly object _mapLock = new();
    readonly List<(long OutFrame, double SrcTime)> _map = [];
    long _playedOffset;
    double _rate = 1.0;
    float _volume = 0.9f;
    double _pausedPos;
    string? _outputDeviceId;

    public double Duration { get; private set; }
    public bool Loaded => _reader != null;
    public string OutputInfo { get; private set; } = "";
    public event EventHandler? Ended;

    public bool IsPlaying
    {
        get
        {
            try { return _out?.PlaybackState == PlaybackState.Playing; }
            catch { return false; }
        }
    }

    public void Load(string path)
    {
        lock (_sync)
        {
            UnloadCore();
            _reader = new AudioFileReader(path) { Volume = _volume };
            Duration = _reader.TotalTime.TotalSeconds;
            BuildSource();
            BuildOutput();
            lock (_mapLock)
            {
                _map.Clear();
                _playedOffset = 0;
            }
            _pausedPos = 0;
        }
    }

    void BuildSource()
    {
        if (_shift != null) _shift.PositionMap -= OnMap;
        _wsola = new WsolaSampleProvider(_reader!);
        _shift = new PitchShiftProvider(_wsola, _pitch);
        _shift.PositionMap += OnMap;
        ApplyRate();
    }

    void ApplyRate()
    {
        if (_wsola is { } w && _shift is { } s) w.Rate = _rate / s.Ratio;
    }

    /// <summary>音源の移調(半音、−12〜+12)。速さは変わらない。再生中なら位置を保って続行。</summary>
    public int PitchSemitones
    {
        get => _pitch;
        set
        {
            lock (_sync)
            {
                value = Math.Clamp(value, -12, 12);
                if (value == _pitch) return;
                _pitch = value;
                if (_reader != null) Rebuild(newSource: true);
            }
        }
    }

    void OnMap(long frame, double srcTime)
    {
        lock (_mapLock)
        {
            _map.Add((frame, srcTime));
            if (_map.Count > 512) _map.RemoveRange(0, 256);
        }
    }

    /// <summary>再生スレッドが例外で死んだ場合の内容(調査用)。</summary>
    public Exception? LastPlaybackError { get; private set; }

    void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null) LastPlaybackError = e.Exception;
        var r = _reader;
        if (r != null && r.CurrentTime >= r.TotalTime - TimeSpan.FromSeconds(0.5))
        {
            _pausedPos = Duration;
            Ended?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>指定デバイスを開けず既定へフォールバックしたか(直近の出力作成)。</summary>
    public bool OutputFellBack { get; private set; }
    public Exception? LastOutputError { get; private set; }

    /// <summary>出力を作成して Init まで行う。WASAPI が Init で拒否したら既定へ切替。</summary>
    void BuildOutput()
    {
        _out = CreateOutput();
        _out.PlaybackStopped += OnStopped;
        try
        {
            _out.Init(_shift);
        }
        catch (Exception ex) when (_out is not WaveOutEvent)
        {
            // WasapiOut は Init 時にデバイスを掴むので、失敗はここで出る
            OutputFellBack = true;
            LastOutputError = ex;
            _out.PlaybackStopped -= OnStopped;
            try { _out.Dispose(); } catch { }
            OutputInfo = "既定のデバイス";
            _out = new WaveOutEvent { DesiredLatency = 150 };
            _out.PlaybackStopped += OnStopped;
            _out.Init(_shift);
        }
    }

    IWavePlayer CreateOutput()
    {
        OutputFellBack = false;
        LastOutputError = null;
        if (!string.IsNullOrEmpty(_outputDeviceId))
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                var dev = en.GetDevice(_outputDeviceId);
                var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 150);
                OutputInfo = dev.FriendlyName;
                return o;
            }
            catch (Exception ex)
            {
                // 開けなければ既定へ(呼び出し側が OutputFellBack で検知して案内する)
                OutputFellBack = true;
                LastOutputError = ex;
            }
        }
        OutputInfo = "既定のデバイス";
        return new WaveOutEvent { DesiredLatency = 150 };
    }

    /// <summary>出力デバイスを切り替える(再生中なら位置を保って続行)。</summary>
    public void SetOutputDevice(string? deviceId)
    {
        lock (_sync)
        {
            _outputDeviceId = deviceId;
            if (_reader == null || _wsola == null) return;
            Rebuild(newSource: false);
        }
    }

    /// <summary>出力(と必要なら加工段)を作り直し、元の位置から続ける。_sync 保持で呼ぶ。</summary>
    void Rebuild(bool newSource)
    {
        bool wasPlaying = IsPlaying;
        double pos = Position;
        if (_out != null)
        {
            _out.PlaybackStopped -= OnStopped;
            try { _out.Dispose(); } catch { }
            _out = null;
        }
        if (newSource) BuildSource();
        BuildOutput();
        SeekCore(pos);
        if (wasPlaying) PlayCore();
    }

    public void Play()
    {
        lock (_sync) PlayCore();
    }

    void PlayCore()
    {
        if (_out == null || _wsola == null) return;
        if (_out.PlaybackState == PlaybackState.Stopped)
        {
            // Stop 後は GetPosition が 0 に戻るため、対応表を張り直す
            long produced = _shift?.ProducedFrames ?? 0;
            lock (_mapLock)
            {
                _map.Clear();
                _playedOffset = produced;
            }
        }
        _out.Play();
    }

    public void Pause()
    {
        _pausedPos = Position;
        lock (_sync)
        {
            try { _out?.Pause(); } catch { }
        }
    }

    public double Rate
    {
        get => _rate;
        set
        {
            _rate = Math.Clamp(value, 0.25, 1.0);
            ApplyRate();
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_reader != null) _reader.Volume = _volume;
        }
    }

    /// <summary>画面同期用の現在位置(ソース秒)。どのロックとも循環しない。</summary>
    public double Position
    {
        get
        {
            try
            {
                var outDev = _out;
                var wsola = _wsola;
                if (outDev == null || wsola == null) return 0;
                if (outDev.PlaybackState != PlaybackState.Playing) return _pausedPos;
                if (outDev is not IWavePosition wp) return wsola.SourcePositionSeconds;
                var fmt = wp.OutputWaveFormat;
                long played = wp.GetPosition() / (fmt.Channels * fmt.BitsPerSample / 8);
                lock (_mapLock)
                {
                    played += _playedOffset;
                    for (int i = _map.Count - 1; i >= 0; i--)
                    {
                        if (_map[i].OutFrame <= played)
                            return Math.Min(Duration,
                                _map[i].SrcTime + (played - _map[i].OutFrame)
                                                  / (double)fmt.SampleRate * _rate);
                    }
                }
                return wsola.SourcePositionSeconds;
            }
            catch
            {
                return _pausedPos;
            }
        }
    }

    /// <summary>Position が進まない等の調査用。内部状態を1行で返す。</summary>
    public string DebugPosition()
    {
        try
        {
            var outDev = _out;
            var wsola = _wsola;
            if (outDev == null || wsola == null) return "out/wsola=null";
            var st = outDev.PlaybackState;
            if (outDev is not IWavePosition wp) return $"state={st} IWavePosition非対応";
            var fmt = wp.OutputWaveFormat;
            long bytes = wp.GetPosition();
            int mapCount;
            long off;
            lock (_mapLock)
            {
                mapCount = _map.Count;
                off = _playedOffset;
            }
            return $"state={st} fmt={fmt} bytes={bytes} map={mapCount} " +
                   $"off={off} wsolaPos={wsola.SourcePositionSeconds:F2} paused={_pausedPos:F2}" +
                   (LastPlaybackError != null ? $"\n  再生スレッド例外: {LastPlaybackError}" : "");
        }
        catch (Exception ex)
        {
            return "EX: " + ex;
        }
    }

    public void Seek(double t)
    {
        lock (_sync) SeekCore(t);
    }

    void SeekCore(double t)
    {
        if (_reader == null || _wsola == null) return;
        t = Math.Clamp(t, 0, Math.Max(0, Duration - 0.05));
        _reader.CurrentTime = TimeSpan.FromSeconds(t);
        _wsola.Reset(t);
        _shift?.Reset();
        lock (_mapLock) _map.Clear();
        _pausedPos = t;
    }

    public void Unload()
    {
        lock (_sync) UnloadCore();
    }

    void UnloadCore()
    {
        if (_out != null)
        {
            _out.PlaybackStopped -= OnStopped;
            try { _out.Dispose(); } catch { }
            _out = null;
        }
        if (_shift != null) _shift.PositionMap -= OnMap;
        _shift = null;
        _wsola = null;
        _reader?.Dispose();
        _reader = null;
        lock (_mapLock)
        {
            _map.Clear();
            _playedOffset = 0;
        }
        Duration = 0;
        _pausedPos = 0;
    }

    public void Dispose() => Unload();
}
