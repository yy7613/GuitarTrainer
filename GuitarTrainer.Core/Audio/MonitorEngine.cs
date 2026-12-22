using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio.Effects;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// ギター入力をエフェクターボード(アンプを含む)に通して出力デバイスへ流すモニター経路。
/// 入力ブロック(InputEngine)→ PedalBoard → BufferedWaveProvider → WASAPI/WinMM 出力。
/// 遅延はバッファぶん(実測 50〜120ms)。ゼロレイテンシが欲しい場合は
/// IXO12 本体のダイレクトモニタを使う(その場合エフェクターとアンプはオフに)。
/// 試聴(StartDemo)では、入力の代わりに内蔵のギターフレーズを同じボードに通す。
/// </summary>
public sealed class MonitorEngine : IDisposable
{
    public PedalBoard Board { get; } = new();
    BufferedWaveProvider? _buf;
    IWavePlayer? _out;
    float[] _l = [], _r = [], _mix = [];
    byte[] _bytes = [];

    public bool Running { get; private set; }
    public bool Demo { get; private set; }
    /// <summary>試聴の音量(曲の音量つまみに合わせる)。</summary>
    public float DemoVolume { get; set; } = 0.9f;
    public string Info { get; private set; } = "";

    public AmpPreset Preset
    {
        get => Board.Amp.Sim.Preset;
        set => Board.Amp.Sim.Preset = value;
    }

    public void Start(int inputSampleRate, string? outputDeviceId)
    {
        Stop();
        Board.Configure(inputSampleRate);
        var buf = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(inputSampleRate, 2))
        {
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromMilliseconds(500),
            ReadFully = true,   // データが無い間は無音(ストリームを止めない)
        };
        Open(buf, outputDeviceId);
        _buf = buf;
        Running = true;
    }

    /// <summary>ギターをつながなくても音作りを試せるように、内蔵フレーズを繰り返し流す。</summary>
    public void StartDemo(string? outputDeviceId)
    {
        Stop();
        Board.Configure(DemoPhrase.SampleRate);
        Open(new DemoSource(this).ToWaveProvider(), outputDeviceId);
        Running = Demo = true;
    }

    void Open(IWaveProvider src, string? outputDeviceId)
    {
        WasapiOut? o = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            var dev = string.IsNullOrEmpty(outputDeviceId)
                ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : en.GetDevice(outputDeviceId);
            o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 30);
            o.Init(src);
            o.Play();
            _out = o;
            Info = $"{dev.FriendlyName}(WASAPI 30ms)";
        }
        catch
        {
            o?.Dispose();
            var w = new WaveOutEvent { DesiredLatency = 80, NumberOfBuffers = 4 };
            w.Init(src);
            w.Play();
            _out = w;
            Info = "既定のデバイス(WinMM 80ms)";
        }
    }

    /// <summary>入力スレッドから呼ばれる。モノラルブロックを処理して出力キューへ。</summary>
    public void Feed(float[] mono, int count)
    {
        var buf = _buf;
        if (!Running || buf == null || count <= 0) return;

        if (_l.Length < count) (_l, _r, _mix, _bytes) = (new float[count], new float[count], new float[count * 2], new byte[count * 8]);
        Array.Copy(mono, _l, count);
        Board.Process(_l, _r, count);
        for (int i = 0; i < count; i++) (_mix[2 * i], _mix[2 * i + 1]) = (_l[i], _r[i]);
        Buffer.BlockCopy(_mix, 0, _bytes, 0, count * 8);

        // 遅延がたまってきたら捨てて詰める(ドリフト対策)
        if (buf.BufferedDuration.TotalMilliseconds > 140)
            buf.ClearBuffer();
        buf.AddSamples(_bytes, 0, count * 8);
    }

    public void Stop()
    {
        Running = Demo = false;
        _buf = null;
        try { _out?.Stop(); } catch { }
        _out?.Dispose();
        _out = null;
        Info = "";
    }

    public void Dispose() => Stop();

    sealed class DemoSource(MonitorEngine owner) : ISampleProvider
    {
        readonly float[] _dry = DemoPhrase.Render();
        float[] _a = [], _b = [];
        int _pos;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(DemoPhrase.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            int n = count / 2;
            if (_a.Length < n) (_a, _b) = (new float[n], new float[n]);
            for (int i = 0; i < n; i++)
            {
                _a[i] = _dry[_pos];
                if (++_pos >= _dry.Length) _pos = 0;
            }
            owner.Board.Process(_a, _b, n);
            float volume = owner.DemoVolume;
            // buffer は NAudio の WaveBuffer 由来のことがあるので、添字で書き込む(docs/03)
            for (int i = 0; i < n; i++)
            {
                buffer[offset + 2 * i] = _a[i] * volume;
                buffer[offset + 2 * i + 1] = _b[i] * volume;
            }
            return 2 * n;
        }
    }
}

/// <summary>試聴用の短いフレーズ(オリジナル)。低音のリフ → コード → 伸ばす単音で、歪みと揺れの両方が分かる。</summary>
public static class DemoPhrase
{
    public const int SampleRate = 44100;

    public static float[] Render()
    {
        const double beat = 60.0 / 100;
        var y = new float[(int)(16 * beat * SampleRate)];
        void Pluck(double at, int midi, double len, float gain = 0.22f)
        {
            var p = DemoSong.RenderPluck(MusicNames.MidiToHz(midi), len * beat);
            int from = (int)(at * beat * SampleRate);
            for (int i = 0; i < p.Length && from + i < y.Length; i++) y[from + i] += gain * p[i];
        }
        foreach (var (at, midi) in new[] { (0, 40), (0.5, 40), (1, 43), (1.5, 45), (2, 40), (2.5, 40), (3, 46), (3.5, 45) })
        {
            Pluck(at, midi, 0.45);
            Pluck(at, midi + 7, 0.45, 0.15f);
        }
        int k = 0;
        foreach (int m in new[] { 45, 52, 57, 60, 64 }) Pluck(4 + 0.03 * k++, m, 3.6, 0.12f);
        k = 0;
        foreach (int m in new[] { 48, 52, 55, 60, 64, 60, 55, 52 }) Pluck(8 + 0.5 * k++, m, 1.6, 0.16f);
        foreach (var (at, midi, len) in new[] { (12.0, 69, 0.9), (13, 72, 0.9), (14, 76, 1.9) }) Pluck(at, midi, len, 0.25f);
        // ピーク -9dBFS(入力の音量を適正に合わせたときの、やや強いピッキング)にそろえる
        float peak = y.Max(Math.Abs);
        for (int i = 0; i < y.Length; i++) y[i] *= 0.35f / peak;
        return y;
    }
}
