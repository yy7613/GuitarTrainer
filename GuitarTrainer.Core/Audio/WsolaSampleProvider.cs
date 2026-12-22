using NAudio.Wave;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// WSOLA 方式のタイムストレッチ(ピッチ保持のまま 0.25〜2.0 倍速)。
/// UI の速度は 0.5〜1.0 倍。1.0 倍超は移調で音を下げるとき(PitchShiftProvider)に使う。rate=1.0 のときは素通し。
/// 出力フレーム位置 → ソース時刻の対応を PositionMap で通知する(UI 同期用)。
/// </summary>
public sealed class WsolaSampleProvider : ISampleProvider
{
    readonly ISampleProvider _source;
    readonly int _ch;
    readonly int _sr;
    readonly int _win;       // 相関窓+クロスフェード長(フレーム)
    readonly int _hopOut;    // 1ブロックで出すフレーム数 = _win/2
    readonly int _search;    // 探索範囲 ±(フレーム)

    readonly object _sync = new();
    double _rate = 1.0;

    // ソースキャッシュ(インターリーブ、絶対フレーム位置つき)
    float[] _cache;
    long _cacheStart;
    int _cacheCount;
    bool _sourceEnded;

    double _inputPos;        // ソース上の現在位置(フレーム、小数)
    float[] _tail;           // 次のクロスフェードで消えていく側(_hopOut フレーム)
    bool _tailValid;

    float[] _fifo;
    int _fifoStart, _fifoCount;   // サンプル(=フレーム×ch)単位
    long _producedFrames;
    readonly List<(long Frame, double SrcTime)> _pendingMaps = [];

    /// <summary>(出力フレーム通算, その時点のソース秒)。
    /// デッドロック防止のため、内部ロックを離した後に Read() の末尾で発火する。</summary>
    public event Action<long, double>? PositionMap;

    public WaveFormat WaveFormat => _source.WaveFormat;

    public double Rate
    {
        get { lock (_sync) return _rate; }
        set { lock (_sync) _rate = Math.Clamp(value, 0.25, 2.0); }
    }

    public double SourcePositionSeconds
    {
        get { lock (_sync) return _inputPos / _sr; }
    }

    public long ProducedFrames
    {
        get { lock (_sync) return _producedFrames; }
    }

    public WsolaSampleProvider(ISampleProvider source)
    {
        _source = source;
        _ch = source.WaveFormat.Channels;
        _sr = source.WaveFormat.SampleRate;
        _win = (int)(_sr * 0.06) & ~1;
        _hopOut = _win / 2;
        _search = (int)(_sr * 0.010);
        _cache = new float[(_win + 4 * _search + _hopOut * 4 + 4096) * _ch];
        _fifo = new float[(_hopOut * 4 + 4096) * _ch];
        _tail = new float[_hopOut * _ch];
    }

    /// <summary>シーク後に呼ぶ。ソース側は呼び出し元が位置変更済みであること。</summary>
    public void Reset(double sourceSeconds)
    {
        lock (_sync)
        {
            long f = (long)(sourceSeconds * _sr);
            _cacheStart = f;
            _cacheCount = 0;
            _sourceEnded = false;
            _inputPos = f;
            _tailValid = false;
            _fifoStart = _fifoCount = 0;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int n;
        (long, double)[]? maps = null;
        lock (_sync)
        {
            while (_fifoCount < count)
            {
                if (!Synthesize()) break;
            }
            n = Math.Min(count, _fifoCount);
            // 注意: buffer は NAudio の WaveBuffer(実行時型は byte[])のことがあり、
            // Array.Copy は実行時型検査で落ちる。必ずインデックスで書き込むこと
            for (int i = 0; i < n; i++)
                buffer[offset + i] = _fifo[_fifoStart + i];
            _fifoStart += n;
            _fifoCount -= n;
            if (_fifoCount == 0) _fifoStart = 0;
            if (_pendingMaps.Count > 0)
            {
                maps = [.. _pendingMaps];
                _pendingMaps.Clear();
            }
        }
        // ロックを離してから通知(購読側が別のロックを取ってもデッドロックしない)
        if (maps != null)
            foreach (var (f, t) in maps)
                PositionMap?.Invoke(f, t);
        return n;
    }

    // ---- 内部

    bool Synthesize()
    {
        if (Math.Abs(_rate - 1.0) < 0.001) return SynthesizeBypass();

        long basePos = Math.Max(_cacheStart, (long)Math.Round(_inputPos) - _search);
        int need = _win + 2 * _search;
        EnsureCache(basePos, need);
        long avail = _cacheStart + _cacheCount - basePos;
        if (avail < need)
        {
            if (!_sourceEnded) return false;
            return DrainTailAndCache(basePos, avail);
        }

        int baseIdx = (int)(basePos - _cacheStart);
        if (!_tailValid)
        {
            // 初回: 現在位置の窓をそのまま出す
            int at = (int)Math.Clamp(Math.Round(_inputPos) - _cacheStart, 0, _cacheCount - _win);
            PushFifo(_cache, (at) * _ch, _hopOut);
            SaveTail(at + _hopOut);
            _tailValid = true;
        }
        else
        {
            // tail と最も滑らかにつながる候補位置を探す(モノ相関、2サンプル間引き)
            int bestK = 0;
            double best = double.MinValue;
            for (int k = 0; k <= 2 * _search; k += 2)
            {
                double corr = 0;
                int cand = (baseIdx + k) * _ch;
                for (int i = 0; i < _hopOut; i += 2)
                {
                    double a = 0, b = 0;
                    for (int c = 0; c < _ch; c++)
                    {
                        a += _tail[i * _ch + c];
                        b += _cache[cand + i * _ch + c];
                    }
                    corr += a * b;
                }
                if (corr > best) { best = corr; bestK = k; }
            }
            int seg = baseIdx + bestK;
            EmitCrossfade(seg);
            SaveTail(seg + _hopOut);
            _pendingMaps.Add((_producedFrames, (double)(basePos + bestK) / _sr));
        }
        _inputPos += _hopOut * _rate;
        return true;
    }

    bool SynthesizeBypass()
    {
        long pos = (long)Math.Round(_inputPos);
        int block = _hopOut;
        EnsureCache(pos, block);
        int got = (int)Math.Min(block, _cacheStart + _cacheCount - pos);
        if (got <= 0) return false;
        _pendingMaps.Add((_producedFrames, (double)pos / _sr));
        PushFifo(_cache, (int)(pos - _cacheStart) * _ch, got);
        _inputPos = pos + got;
        _tailValid = false;
        return true;
    }

    bool DrainTailAndCache(long basePos, long avail)
    {
        // ソース末尾: tail をそのまま吐いて終了
        if (_tailValid)
        {
            PushFifoRaw(_tail, 0, _hopOut * _ch);
            _tailValid = false;
            return true;
        }
        if (avail > 0)
        {
            PushFifo(_cache, (int)(basePos - _cacheStart) * _ch, (int)avail);
            _inputPos = basePos + avail;
            _cacheCount = 0;
            _cacheStart = basePos + avail;
            return true;
        }
        return false;
    }

    void EmitCrossfade(int segIdx)
    {
        int baseSample = segIdx * _ch;
        EnsureFifoCapacity(_hopOut * _ch);   // 先に確保(コンパクションで _fifoStart が動く)
        int start = _fifoStart + _fifoCount;
        for (int i = 0; i < _hopOut; i++)
        {
            float w = (float)i / _hopOut;
            for (int c = 0; c < _ch; c++)
            {
                _fifo[start + i * _ch + c] =
                    _tail[i * _ch + c] * (1 - w) + _cache[baseSample + i * _ch + c] * w;
            }
        }
        _fifoCount += _hopOut * _ch;
        _producedFrames += _hopOut;
    }

    void SaveTail(int frameIdx)
    {
        Array.Copy(_cache, frameIdx * _ch, _tail, 0, _hopOut * _ch);
    }

    void PushFifo(float[] src, int srcSampleIdx, int frames)
    {
        PushFifoRaw(src, srcSampleIdx, frames * _ch);
    }

    void PushFifoRaw(float[] src, int srcSampleIdx, int samples)
    {
        EnsureFifoCapacity(samples);
        Array.Copy(src, srcSampleIdx, _fifo, _fifoStart + _fifoCount, samples);
        _fifoCount += samples;
        _producedFrames += samples / _ch;
    }

    void EnsureFifoCapacity(int add)
    {
        if (_fifoStart + _fifoCount + add <= _fifo.Length)
        {
            return;
        }
        if (_fifoCount + add <= _fifo.Length)
        {
            Array.Copy(_fifo, _fifoStart, _fifo, 0, _fifoCount);
            _fifoStart = 0;
            return;
        }
        var bigger = new float[Math.Max(_fifo.Length * 2, _fifoCount + add)];
        Array.Copy(_fifo, _fifoStart, bigger, 0, _fifoCount);
        _fifo = bigger;
        _fifoStart = 0;
    }

    void EnsureCache(long from, int frames)
    {
        // 前方の不要分を捨てる
        if (from > _cacheStart)
        {
            int drop = (int)Math.Min(from - _cacheStart, _cacheCount);
            if (drop > 0)
            {
                Array.Copy(_cache, drop * _ch, _cache, 0, (_cacheCount - drop) * _ch);
                _cacheCount -= drop;
                _cacheStart += drop;
            }
            if (_cacheCount == 0) _cacheStart = from;
        }
        // 後方を読み足す
        long targetEnd = from + frames;
        while (!_sourceEnded && _cacheStart + _cacheCount < targetEnd)
        {
            int wantFrames = (int)(targetEnd - _cacheStart - _cacheCount) + _hopOut;
            int wantSamples = wantFrames * _ch;
            if ((_cacheCount + wantFrames) * _ch > _cache.Length)
            {
                var bigger = new float[(_cacheCount + wantFrames) * _ch * 2];
                Array.Copy(_cache, bigger, _cacheCount * _ch);
                _cache = bigger;
            }
            int n = _source.Read(_cache, _cacheCount * _ch, wantSamples);
            if (n <= 0) { _sourceEnded = true; break; }
            _cacheCount += n / _ch;
        }
    }
}
