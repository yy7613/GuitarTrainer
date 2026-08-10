namespace GuitarTrainer.Core.Analysis;

/// <summary>曲解析に適用する入力制約。</summary>
public static class AnalysisConstraints
{
    public const double MinDurationSeconds = 1.0;
    public const int MaxDurationSeconds = 20 * 60;

    /// <summary>音源の長さが解析対象内か検証する。</summary>
    public static void ValidateDuration(double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        if (durationSeconds < MinDurationSeconds)
            throw new InvalidOperationException("1秒未満の音源は解析できません");
        if (durationSeconds > MaxDurationSeconds)
            throw new InvalidOperationException("20分を超える音源は解析対象外です");
    }
}
