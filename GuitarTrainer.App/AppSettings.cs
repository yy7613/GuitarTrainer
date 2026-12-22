using System.IO;
using System.Text.Json;
using GuitarTrainer.Core;
using GuitarTrainer.Core.Audio.Effects;

namespace GuitarTrainer.App;

/// <summary>設定と自己ベストをプロジェクトルートの settings.json に永続化する。</summary>
public sealed class AppSettings
{
    public int LatencyMs { get; set; } = 80;
    public string? DeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public string? LastSong { get; set; }
    public string Difficulty { get; set; } = "normal";
    public string AmpPreset { get; set; } = "off";
    /// <summary>いまのエフェクターボード。BoardPreset が空なら自分の設定。</summary>
    public BoardState? Board { get; set; }
    public string BoardPreset { get; set; } = "";
    /// <summary>おすすめの音に切り替える前の、自分の設定。</summary>
    public BoardState? MyBoard { get; set; }
    public string MyBoardAmp { get; set; } = "off";
    public string Mode { get; set; } = "melody";
    public double Volume { get; set; } = 0.9;
    public double PxPerSec { get; set; } = 160;
    public string Target { get; set; } = "Melody";
    public bool ShowScale { get; set; } = true;
    /// <summary>曲ごとの移調(半音)。</summary>
    public Dictionary<string, int> Transpose { get; set; } = [];
    public string GuideId { get; set; } = "scale-major";
    public int GuideTonic { get; set; } = 9;
    public string GuideForm { get; set; } = "Root6";
    public string GuidePattern { get; set; } = "UpDown";
    public Dictionary<string, int> Bests { get; set; } = [];

    static string FilePath => Path.Combine(ProjectPaths.Root, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 設定保存失敗は致命的ではない
        }
    }
}
