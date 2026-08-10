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
            throw new NotSupportedException($"{sp.WaveFormat.Channels}ch 音源は未対応です(1/2ch のみ)");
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
