namespace GuitarTrainer.Core;

/// <summary>songs/ と cache/ の場所解決。exe から上へたどって guitar_trainer 直下を探す。</summary>
public static class ProjectPaths
{
    static string? _root;

    public static string Root
    {
        get
        {
            if (_root != null) return _root;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "GuitarTrainer.sln")) ||
                    File.Exists(Path.Combine(dir.FullName, "GuitarTrainer.slnx")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "songs")))
                {
                    _root = dir.FullName;
                    return _root;
                }
            }
            _root = AppContext.BaseDirectory;
            return _root;
        }
    }

    public static string Songs
    {
        get { var p = Path.Combine(Root, "songs"); Directory.CreateDirectory(p); return p; }
    }

    public static string Cache
    {
        get { var p = Path.Combine(Root, "cache"); Directory.CreateDirectory(p); return p; }
    }

    public static string CachePathFor(string audioFileName) =>
        Path.Combine(Cache, audioFileName + ".json");

    /// <summary>キャッシュが音源より新しければ有効。</summary>
    public static bool IsAnalyzed(string audioFileName)
    {
        var audio = Path.Combine(Songs, audioFileName);
        var cache = CachePathFor(audioFileName);
        return File.Exists(cache) && File.Exists(audio) &&
               File.GetLastWriteTimeUtc(cache) >= File.GetLastWriteTimeUtc(audio);
    }
}
