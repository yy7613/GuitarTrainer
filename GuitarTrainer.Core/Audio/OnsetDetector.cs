namespace GuitarTrainer.Core.Audio;

/// <summary>
/// アタック検出。単音用(Note)と、鳴り続ける和音の上でも拾えるストローク用(Strum)を分けて返す。
/// ストロークは音量があまり増えないので、弦をこすった瞬間の高域の増加も見る。
/// </summary>
public sealed class OnsetDetector
{
    double _lastRms, _lastF0, _lastHigh, _slowHigh;
    long _lastNote = -1000, _lastStrum = -1000;

    /// <summary>Picked は、音量の立ち上がりを伴う(=ピッキングした)アタックか。</summary>
    public readonly record struct Result(bool Note, bool Strum, bool Picked);

    public Result Process(ReadOnlySpan<float> frame, double f0, double rms, long nowMs)
    {
        // 新しく入った後半だけの高域(1 階差分)エネルギー
        double high = 0;
        for (int i = frame.Length / 2 + 1; i < frame.Length; i++)
        {
            double d = frame[i] - frame[i - 1];
            high += d * d;
        }
        high = Math.Sqrt(high / Math.Max(1, frame.Length / 2));

        bool volJump = rms > 0.006 && rms > _lastRms * 1.9;
        bool fromSilence = f0 > 0 && _lastF0 <= 0 && rms > 0.006;
        bool pitchChange = f0 > 0 && _lastF0 > 0 && Math.Abs(12 * Math.Log2(f0 / _lastF0)) > 0.8;
        bool scrape = rms > 0.006 && high > 1.35 * _lastHigh && high > 1.25 * _slowHigh;

        bool note = (volJump || fromSilence || pitchChange) && nowMs - _lastNote > 60;
        bool strum = (volJump || scrape) && nowMs - _lastStrum > 90;
        if (note) _lastNote = nowMs;
        if (strum) _lastStrum = nowMs;
        _lastRms = rms;
        _lastF0 = f0;
        _lastHigh = high;
        _slowHigh = 0.7 * _slowHigh + 0.3 * high;
        return new Result(note, strum, volJump || fromSilence || scrape);
    }
}
