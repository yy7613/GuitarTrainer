using System.Globalization;
using System.Text.RegularExpressions;
using GuitarTrainer.Core.Analysis;

namespace GuitarTrainer.Core.Learning;

/// <summary>
/// 教材用の短い TAB 記法を譜面にする。空白区切りで、| は見やすさのための区切り。
///   5.3:8     5弦3フレットを 8 分音符(長さは省略すると直前と同じ)
///   長さ      1 2 4 8 16。末尾 . で付点、t で三連(8t = 8分三連)
///   r         休符
///   奏法      フレットの後ろに h=ハンマリング p=プリング s=スライド t=タッピング
///             m=ブリッジミュート o=ハーモニクス v=ビブラート b1/b2=半音/全音チョーキング
///   @Am7      ここからコードを Am7 にする
///   D U X     ダウン/アップストローク、ブラッシング(左手で消音して鳴らす)
/// </summary>
public static partial class TabScript
{
    [GeneratedRegex(@"^(?:(?<s>[1-6])\.(?<f>\d+)(?<q>[hpstmov]|b[12])?|(?<w>[rDUX]))(?::(?<d>\d+)(?<m>[.t])?)?$")]
    private static partial Regex Token();

    public sealed record Score(List<NoteEvent> Notes, List<(double Start, string Name)> Chords, double Beats);

    /// <summary>時刻は拍単位で返す。swing では 8 分の裏を三連の 3 つ目へ遅らせる。</summary>
    public static Score Parse(string text, bool swing = false)
    {
        var notes = new List<NoteEvent>();
        var chords = new List<(double, string)>();
        double t = 0, len = 1;
        double Swung(double x) => swing && Math.Abs(x - Math.Floor(x) - 0.5) < 1e-6 ? Math.Floor(x) + 2.0 / 3 : x;

        foreach (var tok in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (tok == "|") continue;
            if (tok[0] == '@') { chords.Add((t, tok[1..])); continue; }
            var m = Token().Match(tok);
            if (!m.Success) throw new FormatException($"TAB 記法が読めません: {tok}");
            if (m.Groups["d"].Success)
            {
                len = 4.0 / int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture);
                len *= m.Groups["m"].Value switch { "." => 1.5, "t" => 2.0 / 3, _ => 1 };
            }
            string w = m.Groups["w"].Value;
            if (w != "r")
            {
                double start = Swung(t), end = Swung(t + len);
                var n = new NoteEvent { T = start, D = end - start };
                if (w != "")
                {
                    n.Technique = w == "X" ? Technique.Brush : Technique.Strum;
                    n.PickUp = w == "U";
                }
                else
                {
                    n.StringIndex = 6 - int.Parse(m.Groups["s"].Value);
                    n.Fret = int.Parse(m.Groups["f"].Value);
                    n.Midi = MusicNames.OpenStrings[n.StringIndex] + n.Fret;
                    string q = m.Groups["q"].Value;
                    n.Technique = q switch
                    {
                        "h" => Technique.Hammer, "p" => Technique.Pull, "s" => Technique.Slide, "t" => Technique.Tap,
                        "m" => Technique.PalmMute, "o" => Technique.Harmonic, "v" => Technique.Vibrato,
                        "b1" or "b2" => Technique.Bend, _ => Technique.None,
                    };
                    if (n.Technique == Technique.Bend) n.Bend = q[1] - '0';
                    // 8 分・16 分のオルタネイト: 表がダウン、裏がアップ
                    double unit = len <= 0.26 ? 0.25 : 0.5;
                    n.PickUp = (int)Math.Round(t / unit) % 2 == 1;
                }
                notes.Add(n);
            }
            t += len;
        }
        return new Score(notes, chords, t);
    }

    /// <summary>"F#m7" → (6, "m7")。</summary>
    public static (int Root, string Quality) ParseChord(string name)
    {
        int root = "C D EF G A B".IndexOf(name[0]);
        if (root < 0 || name[0] == ' ') throw new FormatException($"コード名が読めません: {name}");
        int i = 1;
        if (name.Length > 1 && name[1] is '#' or 'b') { root += name[1] == '#' ? 1 : -1; i = 2; }
        string q = name[i..] switch { "" => "maj", "m" => "min", var x => x };
        if (!ChordShapes.Qualities.Contains(q)) throw new FormatException($"コード名が読めません: {name}");
        return (MusicKey.Mod12(root), q);
    }
}
