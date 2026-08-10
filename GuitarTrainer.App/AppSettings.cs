using System.IO;
using System.Text.Json;
using GuitarTrainer.Core;

namespace GuitarTrainer.App;

/// <summary>設定と自己ベストの永続化(guitar_trainer/settings.json)。</summary>
public sealed class AppSettings
{
    public int LatencyMs { get; set; } = 80;
    public string? DeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public string? LastSong { get; set; }
    public string Difficulty { get; set; } = "normal";
    public string AmpPreset { get; set; } = "off";
    public string Mode { get; set; } = "melody";
    public double Volume { get; set; } = 0.9;
    public double PxPerSec { get; set; } = 160;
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
