using System.Text.Json;
using System.Text.Json.Serialization;

namespace GuitarTrainer.Core.Analysis;

/// <summary>解析結果を永続化する JSON スキーマ。</summary>
public sealed class AnalysisResult
{
    public string File { get; set; } = "";
    public double Duration { get; set; }
    public double Tempo { get; set; }
    public double[] Beats { get; set; } = [];
    public double[] Bars { get; set; } = [];
    public string[] Tuning { get; set; } = [];
    public List<ChordSegment> Chords { get; set; } = [];
    public List<NoteEvent> Notes { get; set; } = [];

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    public static AnalysisResult FromJson(string json) =>
        JsonSerializer.Deserialize<AnalysisResult>(json, JsonOpts)
        ?? throw new InvalidDataException("解析 JSON が読めません");
}

public sealed class ChordSegment
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Label { get; set; } = "";
    public int Root { get; set; }
    public string Quality { get; set; } = "maj";
    public int[] Frets { get; set; } = [];
}

public sealed class NoteEvent
{
    public double T { get; set; }
    public double D { get; set; }
    public int Midi { get; set; }
    [JsonPropertyName("string")]
    public int StringIndex { get; set; }   // 0=6弦(低音E) … 5=1弦
    public int Fret { get; set; }
    public string Name { get; set; } = "";
}

public static class MusicNames
{
    public static readonly string[] NoteNames =
        ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>6弦→1弦の開放弦 MIDI ノート(標準チューニング)。</summary>
    public static readonly int[] OpenStrings = [40, 45, 50, 55, 59, 64];

    public const int MaxFret = 19;
    public const int GuitarLow = 40;    // E2
    public const int GuitarHigh = 83;   // 1弦19フレット

    public static string NoteName(int midi) =>
        NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1);

    public static double MidiToHz(double midi) => 440.0 * Math.Pow(2, (midi - 69) / 12.0);
    public static double HzToMidi(double hz) => 69 + 12 * Math.Log2(hz / 440.0);
}
