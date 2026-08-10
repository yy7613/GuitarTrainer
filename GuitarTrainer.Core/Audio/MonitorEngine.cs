using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// ギター入力をアンプシミュ(AmpSim)に通して出力デバイスへ流すモニター経路。
/// 入力ブロック(InputEngine)→ AmpSim → BufferedWaveProvider → WASAPI/WinMM 出力。
/// 遅延はバッファぶん(実測 50〜120ms)。ゼロレイテンシが欲しい場合は
/// IXO12 本体のダイレクトモニタを使う(その場合プリセットはオフに)。
/// </summary>
public sealed class MonitorEngine : IDisposable
{
    readonly AmpSim _amp = new();
    BufferedWaveProvider? _buf;
    IWavePlayer? _out;
    float[] _work = [];
    byte[] _bytes = [];
    int _sr;

    public bool Running { get; private set; }
    public string Info { get; private set; } = "";

    public AmpPreset Preset
    {
        get => _amp.Preset;
        set => _amp.Preset = value;
    }

    public void Start(int inputSampleRate, string? outputDeviceId)
    {
        Stop();
        _sr = inputSampleRate;
        _amp.Configure(_sr);
        _buf = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(_sr, 1))
        {
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromMilliseconds(500),
            ReadFully = true,   // データが無い間は無音(ストリームを止めない)
        };
        try
        {
            using var en = new MMDeviceEnumerator();
            var dev = string.IsNullOrEmpty(outputDeviceId)
                ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : en.GetDevice(outputDeviceId);
            var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 30);
            o.Init(_buf);
            o.Play();
            _out = o;
            Info = $"{dev.FriendlyName}(WASAPI 30ms)";
        }
        catch
        {
            var o = new WaveOutEvent { DesiredLatency = 80, NumberOfBuffers = 4 };
            o.Init(_buf);
            o.Play();
            _out = o;
            Info = "既定のデバイス(WinMM 80ms)";
        }
        Running = true;
    }

    /// <summary>入力スレッドから呼ばれる。モノラルブロックを処理して出力キューへ。</summary>
    public void Feed(float[] mono, int count)
    {
        var buf = _buf;
        if (!Running || buf == null || count <= 0) return;

        if (_work.Length < count) _work = new float[count];
        Array.Copy(mono, _work, count);
        _amp.Process(_work, count);

        if (_bytes.Length < count * 4) _bytes = new byte[count * 4];
        Buffer.BlockCopy(_work, 0, _bytes, 0, count * 4);

        // 遅延がたまってきたら捨てて詰める(ドリフト対策)
        if (buf.BufferedDuration.TotalMilliseconds > 140)
            buf.ClearBuffer();
        buf.AddSamples(_bytes, 0, count * 4);
    }

    public void Stop()
    {
        Running = false;
        try { _out?.Stop(); } catch { }
        _out?.Dispose();
        _out = null;
        _buf = null;
        Info = "";
    }

    public void Dispose() => Stop();
}
