using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.Core.Audio;

/// <summary>NAudio による音源デコード(mp3/wav/aiff + MediaFoundation 対応形式)。</summary>
public static class AudioDecoder
{
    public static float[] DecodeMono(string path, int targetSr)
    {
        using var reader = Open(path);
        ISampleProvider sp = reader.ToSampleProvider();
        if (sp.WaveFormat.Channels == 2)
            sp = new StereoToMonoSampleProvider(sp) { LeftVolume = 0.5f, RightVolume = 0.5f };
        else if (sp.WaveFormat.Channels > 2)
            sp = new DownmixProvider(sp);
        if (sp.WaveFormat.SampleRate != targetSr)
            sp = new WdlResamplingSampleProvider(sp, targetSr);

        var chunks = new List<float[]>();
        var buf = new float[targetSr];   // 1秒ずつ
        long total = 0;
        while (true)
        {
            int n = sp.Read(buf, 0, buf.Length);
            if (n <= 0) break;
            var c = new float[n];
            Array.Copy(buf, c, n);
            chunks.Add(c);
            total += n;
            if (total > (long)targetSr * AnalysisConstraints.MaxDurationSeconds)
                throw new InvalidOperationException("20分を超える音源は解析対象外です");
        }
        var y = new float[total];
        int pos = 0;
        foreach (var c in chunks)
        {
            Array.Copy(c, 0, y, pos, c.Length);
            pos += c.Length;
        }
        return y;
    }

    public static WaveStream Open(string path)
    {
        try
        {
            return new AudioFileReader(path);
        }
        catch (Exception first)
        {
            try
            {
                return new MediaFoundationReader(path);
            }
            catch
            {
                throw new NotSupportedException(
                    $"この形式は読めませんでした: {Path.GetFileName(path)}({first.Message})");
            }
        }
    }
}

/// <summary>3ch 以上(5.1ch の動画など)を平均してモノラルにする。</summary>
sealed class DownmixProvider(ISampleProvider source) : ISampleProvider
{
    float[] _buf = [];
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

    public int Read(float[] buffer, int offset, int count)
    {
        int ch = source.WaveFormat.Channels;
        if (_buf.Length < count * ch) _buf = new float[count * ch];
        int frames = source.Read(_buf, 0, count * ch) / ch;
        for (int i = 0; i < frames; i++)
        {
            float s = 0;
            for (int c = 0; c < ch; c++) s += _buf[i * ch + c];
            buffer[offset + i] = s / ch;
        }
        return frames;
    }
}
