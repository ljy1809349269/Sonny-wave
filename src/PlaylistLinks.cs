using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;

namespace SonnyWave;

internal static partial class PlaylistLinks
{
    public const string Net = MusicServices.Net, QQ = MusicServices.QQ;
    internal const int MaxBatch = 20, MaxTextLength = 16_384;
    internal const string Help = "请粘贴网易云或 QQ 音乐的公开歌单链接，也支持 QQ 音乐专辑";
    internal static string Service(Uri u)
    {
        if (!u.IsDefaultPort || u.UserInfo.Length != 0 || u.Scheme is not ("http" or "https")) throw new InvalidDataException(Help);
        return u.IdnHost switch
        {
            "music.163.com" or "y.music.163.com" or "163cn.tv" or "www.163cn.tv" or "m.music.163.com" => Net,
            "y.qq.com" or "c.y.qq.com" or "c6.y.qq.com" or "i.y.qq.com" or "i2.y.qq.com" or "m.y.qq.com" or "u.y.qq.com" => QQ,
            _ => throw new InvalidDataException(Help)
        };
    }
    internal static Uri Extract(string text)
    {
        if (text.Length > MaxTextLength) throw new InvalidDataException(Help);
        foreach (Match match in Regex.Matches(text, @"https?://[^\s<>【】（）""，。！、]+", RegexOptions.IgnoreCase))
        {
            if (!Uri.TryCreate(match.Value.TrimEnd(')', ']', '”', '’', '.', ','), UriKind.Absolute, out var uri)) continue;
            try { Service(uri); return uri; } catch (InvalidDataException) { }
        }
        throw new InvalidDataException(Help);
    }
    internal static string? ParseId(Uri u)
    {
        string service = Service(u);
        string route = u.Fragment.StartsWith("#/") ? u.Fragment[1..] : u.PathAndQuery;
        var bits = route.Split('?', 2);
        string path = bits[0].TrimEnd('/');
        if (service == QQ)
        {
            var album = Regex.Match(path, @"^/(?:n/ryqq/|n/yqq/)?(?:albumDetail|album)/([A-Za-z0-9]+)(?:\.html)?$", RegexOptions.IgnoreCase);
            if (!album.Success && bits.Length == 2 && Regex.IsMatch(path,
                @"/(?:albumDetail|album)(?:/(?:index|detail))?(?:\.html)?$", RegexOptions.IgnoreCase))
                album = Regex.Match(bits[1], @"(?:^|&)(?:albumid|albummid|id)=([A-Za-z0-9]+)(?:&|$)", RegexOptions.IgnoreCase);
            if (album.Success)
            {
                string key = album.Groups[1].Value;
                return NetEaseProvider.ValidId(key) || QQMusicProvider.ValidMid(key) ? MusicServices.AlbumPrefix + key : null;
            }
        }
        var direct = Regex.Match(path, service == Net ? @"^/(?:g/)?(?:m/)?playlist/([1-9][0-9]{0,18})(?:/[0-9]+|\.html)?$" :
            @"^/(?:n/ryqq/|n/yqq/)?(?:playlist|taoge)/([1-9][0-9]{0,18})(?:\.html)?$", RegexOptions.IgnoreCase);
        if (direct.Success) return direct.Groups[1].Value;
        if (bits.Length != 2 || !Regex.IsMatch(path, service == Net ? @"^/(?:g/)?(?:m/)?playlist$" : @"/(?:taoge|playlist|diss|songlist)(?:/(?:index|detail))?(?:\.html)?$", RegexOptions.IgnoreCase)) return null;
        var id = Regex.Match(bits[1], @"(?:^|&)(?:id|disstid|dissid|playlistid)=([1-9][0-9]{0,18})(?:&|$)", RegexOptions.IgnoreCase);
        return id.Success ? id.Groups[1].Value : null;
    }
    internal static Task<MixList> Read(string text, CancellationToken cancel = default, HttpClient? client = null, IProgress<ImportProgress>? progress = null)
        => MusicSources.Shared.Read(text, cancel, client, progress);
}
