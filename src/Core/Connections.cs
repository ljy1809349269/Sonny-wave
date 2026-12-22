namespace SonnyWave;

internal enum MusicApp { Other, NetEase, QQ }
internal record struct MediaSourceInfo(string Id, MusicApp App, bool Playing)
{
    public static MusicApp Identify(string id)
    {
        // Match the executable or a known package, never a song title or a browser tab.
        string leaf = id.Replace('/', '\\').Split('\\')[^1].ToLowerInvariant();
        if (leaf is "cloudmusic" or "cloudmusic.exe" or "netease.cloudmusic" or "netease.cloudmusic.exe" or "网易云音乐" ||
            leaf.StartsWith("1f8b0f94.122165ae053f_") || leaf.StartsWith("netease.cloudmusic_")) return MusicApp.NetEase;
        if (leaf is "qqmusic" or "qqmusic.exe" or "tencent.qqmusic" or "qq音乐" ||
            leaf.StartsWith("tencent.qqmusic_")) return MusicApp.QQ;
        return MusicApp.Other;
    }
    public static string Name(MusicApp app) => app switch { MusicApp.NetEase => "网易云音乐", MusicApp.QQ => "QQ 音乐", _ => "Windows 媒体" };
    internal static MediaSourceInfo? Pick(IEnumerable<MediaSourceInfo> available, MusicApp target, bool locked, string? current)
    {
        var matches = available.Where(x => x.App != MusicApp.Other && (!locked || x.App == target))
            .OrderByDescending(x => x.Playing).ThenByDescending(x => x.Id == current).ThenByDescending(x => x.App == target);
        foreach (var x in matches) return x;
        return null;
    }
}
