using System.Text.Json;
using System.Text.Json.Serialization;

namespace GuitarTrainer.Core.Analysis;

/// <summary>解析結果を永続化する JSON スキーマ。</summary>
public sealed class AnalysisResult
{
    /// <summary>解析エンジンの世代。採譜の精度が変わる変更をしたら上げる。</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; }
    public string File { get; set; } = "";
    public double Duration { get; set; }
    public double Tempo { get; set; }
    public double[] Beats { get; set; } = [];
    public double[] Bars { get; set; } = [];
    public string[] Tuning { get; set; } = ["E2", "A2", "D3", "G3", "B3", "E4"];
    public List<ChordSegment> Chords { get; set; } = [];
    public List<NoteEvent> Notes { get; set; } = [];
    /// <summary>調の区間(転調があれば複数)。</summary>
    public List<KeySegment> Keys { get; set; } = [];
    /// <summary>音源のチューニングずれ(A4=440 からのセント)。</summary>
    public double TuningCents { get; set; }
    public TranscribeTarget Target { get; set; }

    /// <summary>練習ガイドが作った譜面か。運指を指定してあるので間引き・組み直しをしない。</summary>
    [JsonIgnore] public bool IsExercise { get; set; }
    /// <summary>指板に重ねるスケール(練習ガイド用)。無ければ調のメジャー/マイナー。</summary>
    [JsonIgnore] public ScaleDef? Scale { get; set; }
    /// <summary>音名クイズ: フレット番号と押さえる場所を隠し、音名だけを出す。</summary>
    [JsonIgnore] public bool Quiz { get; set; }
    /// <summary>ピッキングの向き(⊓ ∨)を表示する。</summary>
    [JsonIgnore] public bool ShowPicking { get; set; }
    /// <summary>古いエンジンの解析結果か。</summary>
    [JsonIgnore] public bool IsOutdated => Version < CurrentVersion;

    public AnalysisResult CloneShallow() => (AnalysisResult)MemberwiseClone();

    public MusicKey? KeyAt(double t)
    {
        if (Keys.Count == 0) return null;
        foreach (var k in Keys) if (t < k.End) return k.Key;
        return Keys[^1].Key;
    }

    /// <summary>音名とコード名を、その時点の調に合った綴り(A# / Bb)に揃える。</summary>
    public void Respell()
    {
        foreach (var n in Notes)
            n.Name = n.TimingOnly ? "" : KeyAt(n.T)?.SpellNote(n.Midi) ?? MusicNames.NoteName(n.Midi);
        foreach (var c in Chords)
            c.Label = (KeyAt(c.Start)?.Spell(c.Root) ?? MusicNames.NoteNames[c.Root]) + ChordShapes.Suffix(c.Quality);
    }

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    public static AnalysisResult FromJson(string json)
    {
        var r = JsonSerializer.Deserialize<AnalysisResult>(json, JsonOpts)
            ?? throw new InvalidDataException("解析 JSON が読めません");
        // hand(ポジション)を持たない旧キャッシュは運指を付け直す
        FretboardMapper.EnsureAssigned(r.Notes);
        if (r.Keys.Count == 0)
        {
            r.Keys = KeyEstimator.Estimate(r.Chords, r.Notes, r.Duration);
            r.Respell();
        }
        return r;
    }
}

public sealed class ChordSegment
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Label { get; set; } = "";
    public int Root { get; set; }
    public string Quality { get; set; } = "maj";
    public int[] Frets { get; set; } = [];
    /// <summary>辞書と違うフォームのときの指番号(教材用)。</summary>
    [JsonIgnore] public int[]? CustomFingers { get; set; }
    [JsonIgnore] public int[] Fingers => CustomFingers ?? ChordShapes.FingersFor(Root, Quality);
}

/// <summary>奏法。Strum と Brush は音の高さを問わず、タイミングだけで判定する。</summary>
public enum Technique { None, Hammer, Pull, Slide, Bend, Vibrato, PalmMute, Tap, Harmonic, Strum, Brush }

public sealed class NoteEvent
{
    public double T { get; set; }
    public double D { get; set; }
    public int Midi { get; set; }
    [JsonPropertyName("string")]
    public int StringIndex { get; set; }   // 0=6弦(低音E) … 5=1弦
    public int Fret { get; set; }
    /// <summary>ポジション = 人差し指のフレット。小指は Hand+3。開放弦でも手の位置として持つ。</summary>
    public int Hand { get; set; }
    public string Name { get; set; } = "";

    // ---- 以下は教材だけが使う(解析キャッシュには保存しない)
    [JsonIgnore] public Technique Technique { get; set; }
    /// <summary>チョーキングで上げる半音数。</summary>
    [JsonIgnore] public int Bend { get; set; }
    /// <summary>アップピッキング/アップストロークか。</summary>
    [JsonIgnore] public bool PickUp { get; set; }
    [JsonIgnore] public bool TimingOnly => Technique is Technique.Strum or Technique.Brush;
    /// <summary>ピッキングせずに鳴らす音か。</summary>
    [JsonIgnore] public bool IsLegato => Technique is Technique.Hammer or Technique.Pull or Technique.Slide or Technique.Tap;

    /// <summary>使う指。0=開放、1=人差し指 … 4=小指(Fret と Hand から決まる)。</summary>
    [JsonIgnore]
    public int Finger => Fret == 0 ? 0 : Math.Clamp(Fret - Hand + 1, 1, 4);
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
