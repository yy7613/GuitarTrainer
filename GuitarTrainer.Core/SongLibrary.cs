namespace GuitarTrainer.Core;

/// <summary>songs/ への音源の取り込み。</summary>
public static class SongLibrary
{
    /// <summary>
    /// 音源を songs/ にコピーしてファイル名を返す。同じ中身が既にあればそれを使い、
    /// 同名で中身が違うときは「名前 (2)」にして既存の曲を上書きしない。
    /// </summary>
    public static string Import(string source) => Import(source, ProjectPaths.Songs);

    public static string Import(string source, string folder)
    {
        source = Path.GetFullPath(source);
        string stem = Path.GetFileNameWithoutExtension(source), ext = Path.GetExtension(source);
        for (int i = 1; ; i++)
        {
            string name = i == 1 ? stem + ext : $"{stem} ({i}){ext}";
            string dest = Path.Combine(folder, name);
            if (File.Exists(dest))
            {
                if (SameContent(source, dest)) return name;
                continue;
            }
            File.Copy(source, dest);
            // コピーは元の更新日時を引き継ぐ。古い同名キャッシュを有効と誤認しないよう今にする
            File.SetLastWriteTimeUtc(dest, DateTime.UtcNow);
            return name;
        }
    }

    static bool SameContent(string a, string b)
    {
        if (string.Equals(a, Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase)) return true;
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        return System.Security.Cryptography.SHA256.HashData(x)
            .SequenceEqual(System.Security.Cryptography.SHA256.HashData(y));
    }
}
