using System.Threading;
using System.Text.RegularExpressions;
using System.Net.Http;
using System.Text.Json;

namespace SonnyWave;

internal readonly record struct ImportProgress(int Songs, int Completed, int Batches, bool ByTrack = false)
{
    public double Percent => Batches <= 0 ? 0 : Clamp(100d * Completed / Batches, 0, 100);
    public string Detail => ByTrack ? $"已核对 {Completed:N0} / {Songs:N0} 首" : $"共 {Songs:N0} 首   ·   已处理批次  {Completed} / {Batches}";
}

internal sealed record ImportLink(string Url, string Service, string? Id, string? Error);
internal record ImportReview(MixList Incoming, MixList? Previous, int Added, int Removed)
{
    public bool Partial => Incoming.Songs.Count < Incoming.Total;
    public bool Protected => Previous != null && Partial;
    public static ImportReview Compare(MixList next, MusicLibrary library)
    {
        var old = library.Lists.Find(x => x.Service == next.Service && x.Id == next.Id);
        static string Key(Song x) => x.Id.Length > 0 ? x.Id : x.Title + "\n" + x.Artist;
        var remaining = (old?.Songs ?? []).GroupBy(Key).ToDictionary(g => g.Key, g => g.Count());
        int added = 0;
        foreach (string key in next.Songs.Select(Key))
        {
            if (remaining.GetValueOrDefault(key) > 0) remaining[key]--;
            else added++;
        }
        return new(next, old, added, remaining.Values.Sum());
    }
    public string Description(AccountAccess access)
    {
        var list = Incoming;
        string scope = Protected ? "平台返回不完整，已保留原有曲目" : Previous == null ? list.IsQQAlbum ? "专辑" : "新歌单" : $"更新  +{Added}  −{Removed}";
        if (Protected) return $"{list.CountText}   ·   {scope}";
        int unknown = list.Songs.Count(x => x.Cloud && x.File == null && access.Status(x) == null);
        string available = list.Service == PlaylistLinks.QQ ? $"本地匹配 {list.Songs.Count(x => x.File != null)} 首" :
            $"已知可播 {list.Songs.Count(access.Confirmed)} 首" + (unknown > 0 ? $"，待核对 {unknown} 首" : "");
        return $"{scope}   ·   {list.CountText}   ·   {available}";
    }
}

internal static partial class PlaylistLinks
{
    internal static List<ImportLink> Inspect(string text)
    {
        if (text.Length > MaxTextLength) throw new InvalidDataException("内容过长，请分批粘贴链接");
        var rows = new List<ImportLink>();
        var seen = new HashSet<string>();
        foreach (Match m in Regex.Matches(text, @"https?://[^\s<>【】（）""，。！、；]+", RegexOptions.IgnoreCase))
        {
            var value = m.Value.TrimEnd(')', ']', '”', '’', '.', ',', ';');
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) continue;
            string service;
            try { service = Service(uri); }
            catch (InvalidDataException) { rows.Add(new("", "未知来源", null, "只支持网易云歌单、QQ 音乐歌单和专辑")); continue; }
            string? id = ParseId(uri);
            if (!seen.Add(service + ":" + (id ?? uri.AbsoluteUri))) continue;
            string? error = id == null && !Short(uri, service) ? Unsupported(uri, service) : null;
            rows.Add(new(value, service, id, error));
        }
        if (rows.Count == 0) throw new InvalidDataException("没有找到链接，请在分享菜单里选择「复制链接」");
        if (rows.Count > MaxBatch) throw new InvalidDataException($"一次最多导入 {MaxBatch} 个链接，请分批粘贴");
        return rows;
    }
    internal static string Unsupported(Uri uri, string service)
    {
        var route = uri.Fragment.StartsWith("#/") ? uri.Fragment[1..].Split('?')[0] : uri.AbsolutePath;
        if (Regex.IsMatch(route, @"/(?:song|songdetail)(?:/|\.html|$)", RegexOptions.IgnoreCase))
            return service == QQ ? "这是单曲，请打开它所属的专辑或歌单，再分享链接" : "这是单曲，请打开网易云歌单再分享链接";
        if (service == Net && Regex.IsMatch(route, @"/album(?:/|\.html|$)", RegexOptions.IgnoreCase))
            return "网易云音乐暂只支持歌单，请从歌单页分享链接";
        return service == QQ ? "未识别到 QQ 音乐歌单或专辑，请从详情页重新分享" : "未识别到网易云歌单，请从歌单页重新分享";
    }
    internal static bool Short(Uri uri, string service) =>
        uri.IdnHost is "163cn.tv" or "www.163cn.tv" || service == QQ && uri.AbsolutePath is "/base/fcgi-bin/u" or "/base/fcgi-bin/u/" or "/u";
    internal static string Failure(Exception e) => e switch
    {
        InvalidDataException => e.Message,
        OperationCanceledException => "平台响应超时，请重试",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "请求过于频繁，稍后再试",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden } => "内容不存在或未公开，请检查分享链接",
        HttpRequestException => "连接失败，请检查网络后重试",
        JsonException => "平台返回异常，请稍后再试",
        _ => "读取失败，请检查链接和公开状态"
    };
}

internal sealed partial class Widget
{
    internal async Task<ImportReview> ReviewList(string url, CancellationToken ct, IProgress<ImportProgress>? progress = null)
    {
        var incoming = await Task.Run(() => PlaylistLinks.Read(url, ct, progress: progress), ct);
        ct.ThrowIfCancellationRequested();
        var snapshot = new MusicLibrary { Local = Drawer.Library.Local.ToList() };
        var matched = await Task.Run(() => snapshot.Match(incoming), ct);
        ct.ThrowIfCancellationRequested();
        return ImportReview.Compare(matched, Drawer.Library);
    }

    internal async Task CommitPlaylists(IReadOnlyList<ImportReview> reviews)
    {
        var s = Drawer;
        if (libraryReadOnly) throw new IOException("音乐库只读，请检查本地文件");
        if (reviews.Count == 0 || reviews.Any(x => x.Protected)) throw new InvalidDataException("返回曲目不完整，保留了原有曲目");
        MixList? first = null;
        await ChangeLibrary(copy =>
        {
            foreach (var row in reviews.Reverse())
            {
                var mix = row.Incoming;
                var old = copy.Lists.Find(x => x.Service == mix.Service && x.Id == mix.Id);
                if (old != row.Previous) throw new InvalidDataException("音乐库已发生变化，请重新预览");
                first = copy.Put(mix);
            }
        });
        if (closed) return;
        foreach (var row in reviews) InvalidateCover(row.Incoming);
        if (reviews.Count == 1 && s.List != null && s.List == reviews[0].Previous)
        {
            var anchor = s.Tracks.ElementAtOrDefault((int)(s.Scroll / Shelf.Row));
            s.List = first; s.Hover = UiKey.Outside; s.Status = ""; s.Refilter();
            int index = anchor == null || anchor.Id.Length == 0 ? -1 : s.Tracks.FindIndex(x => x.Id == anchor.Id);
            if (index >= 0) s.Scroll = s.Target = Min(index * Shelf.Row, s.Limit);
        }
        else s.Select(0, first);
        if (!s.Open) ToggleLibrary();
        if (reviews.Any(x => x.Incoming.Service == PlaylistLinks.Net) && P.Access.SignedIn) _ = RefreshAccount(incremental: true);
        Hint(reviews.Count == 1 ? $"已{(reviews[0].Previous == null ? "导入" : "更新")} {first!.CountText}" : $"已保存 {reviews.Count} 项");
        Wake();
    }
}
