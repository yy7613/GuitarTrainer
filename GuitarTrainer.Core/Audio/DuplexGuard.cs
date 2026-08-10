using NAudio.CoreAudioApi;

namespace GuitarTrainer.Core.Audio;

/// <summary>
/// 同一オーディオインターフェース(IXO12 等)で入力と出力を同時に使うための番人。
/// この種の機器はクロックが1つなので、Windows 側で入力/出力エンドポイントの
/// サンプルレートが食い違っていると、後から開いた方が 0x88890008 で必ず失敗する。
/// (このPCの IXO12 で実測済み: IN 44100Hz / OUT 48000Hz → 全組み合わせNG、
///  排他モードも Steinberg ドライバは拒否 → レートを揃えるのが唯一の共有モード解)
/// </summary>
public static class DuplexGuard
{
    /// <summary>「ライン (Steinberg IXO12)」→「Steinberg IXO12」(物理デバイス名)。</summary>
    public static string PhysicalName(string friendlyName)
    {
        int a = friendlyName.LastIndexOf('(');
        int b = friendlyName.LastIndexOf(')');
        return a >= 0 && b > a ? friendlyName[(a + 1)..b] : friendlyName;
    }

    public sealed record RateInfo(
        string InName, int InRate, string OutName, int OutRate, string Physical);

    /// <summary>
    /// 入力と出力が同一物理デバイスかつサンプルレート不一致なら詳細を返す。
    /// 問題なし(別デバイス / レート一致 / 取得失敗)なら null。
    /// deviceId が null のときは既定デバイスを見る。
    /// </summary>
    public static RateInfo? CheckMismatch(string? inputDeviceId, string? outputDeviceId)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var inDev = string.IsNullOrEmpty(inputDeviceId)
                ? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
                : en.GetDevice(inputDeviceId);
            var outDev = string.IsNullOrEmpty(outputDeviceId)
                ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : en.GetDevice(outputDeviceId);

            string phys = PhysicalName(inDev.FriendlyName);
            if (phys != PhysicalName(outDev.FriendlyName)) return null;

            int inRate = inDev.AudioClient.MixFormat.SampleRate;
            int outRate = outDev.AudioClient.MixFormat.SampleRate;
            if (inRate == outRate) return null;
            return new RateInfo(inDev.FriendlyName, inRate,
                                outDev.FriendlyName, outRate, phys);
        }
        catch
        {
            return null;
        }
    }
}
