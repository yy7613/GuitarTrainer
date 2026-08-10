using System.Runtime.InteropServices;

using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// IXO12 などの入力を WASAPI 共有モードでキャプチャし、
/// キャプチャスレッド上で MPM ピッチ検出を回す。エコキャン/AGC の類は一切通らない。
/// ドライバによってイベント駆動や小バッファを拒否するもの(0x88890008)があるため、
/// イベント20ms → ポーリング50ms → 明示フォーマットの順で初期化を試す。
/// </summary>
public sealed class InputEngine : IDisposable
{
    public sealed record Detection(double F0, double Clarity, double Rms, long AtMs);

    WasapiCapture? _capture;
    WaveInEvent? _waveIn;
    PitchDetectorMpm? _mpm;
    readonly object _sync = new();
    readonly float[] _ring = new float[1 << 15];   // 直近 32768 モノサンプル
    long _written;
    int _sinceDetect;
    // 2048(43ms@48k)= 応答性と音の変わり目の分離を優先(4096 は実弦の
    // インハーモニシティで低オクターブに倒れやすく劣化した —— 実機で確認済み)
    const int FrameSize = 2048;
    readonly float[] _frame = new float[FrameSize];
    bool _isFloat;
    int _channels = 2;

    public Detection Latest { get; private set; } = new(0, 0, 0, 0);

    /// <summary>最後に検出したアタック(ピッキング/音程変化)の時刻。判定のタイミング基準。</summary>
    public long LastOnsetMs { get; private set; } = -1;

    double _lastRms;
    double _lastF0;

    /// <summary>入力のモノラルブロック(アンプシミュのモニター用)。キャプチャスレッドから発火。</summary>
    public event Action<float[], int>? BlockAvailable;
    float[] _blockBuf = [];

    public bool Running { get; private set; }
    public int SampleRate { get; private set; } = 48000;
    public string DeviceName { get; private set; } = "";
    public string ModeInfo { get; private set; } = "";

    public static List<(string Id, string Name)> Devices()
    {
        var list = new List<(string, string)>();
        using var en = new MMDeviceEnumerator();
        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            list.Add((d.ID, d.FriendlyName));
        return list;
    }

    public void Start(string? deviceId)
    {
        Stop();
        using var en = new MMDeviceEnumerator();
        var dev = string.IsNullOrEmpty(deviceId)
            ? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            : en.GetDevice(deviceId);

        // 互換性の高い順に試す(fmt=null はデバイスの共有ミックス形式)
        (bool EventSync, int BufMs, WaveFormat? Fmt)[] attempts =
        [
            (true, 20, null),
            (false, 50, null),
            (false, 100, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)),
            (false, 100, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)),
            (false, 100, new WaveFormat(48000, 16, 2)),
            (false, 100, new WaveFormat(44100, 16, 2)),
        ];

        Exception? last = null;
        foreach (var (evs, buf, fmt) in attempts)
        {
            WasapiCapture? cap = null;
            try
            {
                cap = new WasapiCapture(dev, evs, buf);
                if (fmt != null) cap.WaveFormat = fmt;
                var wf = cap.WaveFormat;
                _isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat ||
                           (wf is WaveFormatExtensible ext &&
                            ext.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
                if (!_isFloat && wf.BitsPerSample != 16)
                    throw new NotSupportedException($"未対応の入力形式です: {wf}");
                _channels = wf.Channels;
                SampleRate = wf.SampleRate;
                _mpm = new PitchDetectorMpm(SampleRate, FrameSize);
                _written = 0;
                _sinceDetect = 0;
                cap.DataAvailable += OnData;
                cap.StartRecording();   // 非対応ならここで COMException
                _capture = cap;
                DeviceName = dev.FriendlyName;
                ModeInfo = $"{(evs ? "イベント" : "ポーリング")}{buf}ms/{SampleRate}Hz" +
                           (fmt != null ? "/変換" : "");
                Running = true;
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                if (cap != null)
                {
                    cap.DataAvailable -= OnData;
                    try { cap.StopRecording(); } catch { }
                    cap.Dispose();
                }
            }
        }

        // 最終手段: WinMM(WaveInEvent)。古い API だがドライバ互換性は最強
        if (TryWinMm(dev.FriendlyName))
        {
            DeviceName = dev.FriendlyName;
            return;
        }
        throw new InvalidOperationException(Explain(last), last);
    }

    bool TryWinMm(string friendlyName)
    {
        int devNo = -1;   // WAVE_MAPPER = 既定
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            var name = WaveInEvent.GetCapabilities(i).ProductName;   // 31文字で切れる
            if (friendlyName.StartsWith(name, StringComparison.Ordinal) ||
                name.StartsWith(friendlyName, StringComparison.Ordinal))
            {
                devNo = i;
                break;
            }
        }
        try
        {
            var wi = new WaveInEvent
            {
                DeviceNumber = devNo,
                WaveFormat = new WaveFormat(44100, 16, 2),
                BufferMilliseconds = 30,
                NumberOfBuffers = 3,
            };
            _isFloat = false;
            _channels = 2;
            SampleRate = 44100;
            _mpm = new PitchDetectorMpm(SampleRate, FrameSize);
            _written = 0;
            _sinceDetect = 0;
            wi.DataAvailable += OnData;
            wi.StartRecording();
            _waveIn = wi;
            ModeInfo = "WinMM 30ms/44100Hz";
            Running = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    static string Explain(Exception? ex)
    {
        uint hr = ex switch
        {
            COMException ce => (uint)ce.HResult,
            not null => (uint)ex.HResult,
            null => 0,
        };
        return hr switch
        {
            0x88890008 => "このデバイスは WASAPI 共有モードで開けませんでした" +
                          "(フォーマット非対応。Cubase 等の ASIO ホストが専有していないか、" +
                          "サウンド設定でデバイスが有効か確認)",
            0x8889000A => "デバイスが他のアプリに専有されています" +
                          "(Cubase / VOCALOID 等の ASIO を閉じてから再試行)",
            0x80070005 => "マイクアクセスが拒否されています" +
                          "(Windows 設定 → プライバシー → マイク → デスクトップアプリを許可)",
            0x88890004 => "デバイスが見つかりません(切断された可能性。↻ で再取得)",
            _ => ex?.Message ?? "不明なエラー",
        };
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        int frames;
        lock (_sync)
        {
            var wb = new WaveBuffer(e.Buffer);
            int ch = _channels;
            frames = _isFloat ? e.BytesRecorded / 4 / ch : e.BytesRecorded / 2 / ch;
            if (_blockBuf.Length < frames) _blockBuf = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float s = 0;
                if (_isFloat)
                    for (int c = 0; c < ch; c++) s += wb.FloatBuffer[i * ch + c];
                else
                    for (int c = 0; c < ch; c++) s += wb.ShortBuffer[i * ch + c] / 32768f;
                s /= ch;
                _blockBuf[i] = s;
                Push(s);
            }
        }
        // ロック外で通知(キャプチャは単一スレッドなので _blockBuf の再利用は安全)
        BlockAvailable?.Invoke(_blockBuf, frames);
    }

    void Push(float sample)
    {
        _ring[_written & (_ring.Length - 1)] = sample;
        _written++;
        if (++_sinceDetect >= 1024 && _written >= FrameSize)
        {
            _sinceDetect = 0;
            for (int i = 0; i < FrameSize; i++)
                _frame[i] = _ring[(_written - FrameSize + i) & (_ring.Length - 1)];
            var (f0, clarity, rms) = _mpm!.Detect(_frame);
            long now = Environment.TickCount64;
            Latest = new Detection(f0, clarity, rms, now);

            // オンセット検出: 音量の急な立ち上がり / 無音からの発音 / 音程の変化
            bool volJump = rms > 0.006 && rms > _lastRms * 1.9;
            bool fromSilence = f0 > 0 && _lastF0 <= 0 && rms > 0.006;
            bool pitchChange = f0 > 0 && _lastF0 > 0 &&
                Math.Abs(12 * Math.Log2(f0 / _lastF0)) > 0.8;
            if ((volJump || fromSilence || pitchChange) && now - LastOnsetMs > 60)
                LastOnsetMs = now;
            _lastRms = rms;
            _lastF0 = f0;
        }
    }

    /// <summary>直近 n サンプルを時系列順にコピー(ライブクロマ用)。</summary>
    public float[] GetRecent(int n)
    {
        var outp = new float[n];
        lock (_sync)
        {
            long have = Math.Min(_written, Math.Min(n, _ring.Length));
            for (int i = 0; i < have; i++)
                outp[n - (int)have + i] = _ring[(_written - have + i) & (_ring.Length - 1)];
        }
        return outp;
    }

    public void Stop()
    {
        if (_capture != null)
        {
            _capture.DataAvailable -= OnData;
            try { _capture.StopRecording(); } catch { }
            _capture.Dispose();
            _capture = null;
        }
        if (_waveIn != null)
        {
            _waveIn.DataAvailable -= OnData;
            try { _waveIn.StopRecording(); } catch { }
            _waveIn.Dispose();
            _waveIn = null;
        }
        Running = false;
        ModeInfo = "";
        Latest = new Detection(0, 0, 0, 0);
    }

    public void Dispose() => Stop();
}
