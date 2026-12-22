using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// WSOLA の後段で再標本化して音の高さを変える(±12 半音)。
/// 高さを p 倍にすると長さが 1/p になるぶん、前段の WSOLA を rate/p で動かして相殺する。
/// 位置対応表も「この段の出力フレーム」に直して流すので、画面同期はそのまま使える。
/// </summary>
public sealed class PitchShiftProvider : ISampleProvider
{
    const int Half = 8;         // sinc の片側タップ数
    const int Phases = 256;

    readonly WsolaSampleProvider _wsola;
    readonly double _ratio;     // 出力 1 フレームあたりに進む入力フレーム数
    readonly int _ch;
    readonly float[] _kernel;   // [位相][タップ]
    float[] _in = new float[8192];
    int _inFrames;              // _in にあるフレーム数
    double _pos = Half;         // _in 上の読み取り位置(先頭 Half フレームは過去の分)
    bool _ended;
    long _produced;
    readonly object _sync = new();
    readonly List<(long, double)> _pending = [];

    public WaveFormat WaveFormat => _wsola.WaveFormat;
    public double Ratio => _ratio;
    public event Action<long, double>? PositionMap;
    public long ProducedFrames { get { lock (_sync) return _produced; } }

    public PitchShiftProvider(WsolaSampleProvider wsola, int semitones)
    {
        _wsola = wsola;
        _ratio = Math.Pow(2, Math.Clamp(semitones, -12, 12) / 12.0);
        _ch = wsola.WaveFormat.Channels;
        _wsola.PositionMap += OnMap;

        // 高くするときは折り返しを防ぐため、カットオフを 1/ratio に下げる
        double cut = Math.Min(1.0, 1.0 / _ratio) * 0.95;
        _kernel = new float[(Phases + 1) * 2 * Half];
        for (int p = 0; p <= Phases; p++)
        {
            double sum = 0;
            for (int k = 0; k < 2 * Half; k++)
            {
                double x = k - Half + 1 - (double)p / Phases;
                double s = x == 0 ? 1 : Math.Sin(Math.PI * x * cut) / (Math.PI * x * cut);
                double w = Math.Abs(x) >= Half ? 0 : 0.5 + 0.5 * Math.Cos(Math.PI * x / Half);
                _kernel[p * 2 * Half + k] = (float)(s * w);
                sum += s * w;
            }
            for (int k = 0; k < 2 * Half; k++) _kernel[p * 2 * Half + k] /= (float)sum;
        }
        _inFrames = Half;   // 先頭は無音の過去
    }

    void OnMap(long wsolaFrame, double srcTime)
    {
        // Read 中(=_sync 保持中)に同じスレッドから呼ばれる
        _pending.Add(((long)(wsolaFrame / _ratio), srcTime));
    }

    /// <summary>シーク後に呼ぶ。出力フレームの通算は WSOLA 側と同じく続ける。</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _inFrames = Half;
            Array.Clear(_in, 0, Half * _ch);
            _pos = Half;
            _ended = false;
            _pending.Clear();
            _produced = (long)(_wsola.ProducedFrames / _ratio);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / _ch, done = 0;
        (long, double)[]? maps = null;
        lock (_sync)
        {
            while (done < frames)
            {
                int i = (int)_pos;
                if (i + Half >= _inFrames)
                {
                    if (Fill()) continue;
                    break;       // 入力も末尾の余白も使い切った
                }
                int ph = (int)((_pos - i) * Phases) * 2 * Half;
                for (int c = 0; c < _ch; c++)
                {
                    float s = 0;
                    for (int k = 0; k < 2 * Half; k++)
                        s += _kernel[ph + k] * _in[(i - Half + 1 + k) * _ch + c];
                    buffer[offset + done * _ch + c] = s;   // Array.Copy 禁止(WaveBuffer の罠)
                }
                _pos += _ratio;
                done++;
            }
            _produced += done;
            if (_pending.Count > 0) { maps = [.. _pending]; _pending.Clear(); }
        }
        if (maps != null) foreach (var (f, t) in maps) PositionMap?.Invoke(f, t);
        return done * _ch;
    }

    bool Fill()
    {
        if (_ended) return false;
        int keepFrom = Math.Max(0, (int)_pos - Half);
        if (keepFrom > 0)
        {
            Array.Copy(_in, keepFrom * _ch, _in, 0, (_inFrames - keepFrom) * _ch);
            _inFrames -= keepFrom;
            _pos -= keepFrom;
        }
        const int want = 2048;
        if ((_inFrames + want) * _ch > _in.Length) Array.Resize(ref _in, (_inFrames + want) * _ch * 2);
        int n = _wsola.Read(_in, _inFrames * _ch, want * _ch) / _ch;
        if (n <= 0)
        {
            // 最後の音まで畳み込めるよう、余白の無音を 1 回だけ足す
            _ended = true;
            n = Half;
            Array.Clear(_in, _inFrames * _ch, n * _ch);
        }
        _inFrames += n;
        return true;
    }
}
