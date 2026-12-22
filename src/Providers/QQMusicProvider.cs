using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace SonnyWave;

internal sealed class QQMusicProvider(RequestScheduler scheduler) : IPlaylistSource
{
    const int PageSize = 100;
    internal static bool ValidMid(string value) => MusicServices.QQMid(value);

    public Uri Endpoint(string id)
    {
        if (id.StartsWith(MusicServices.AlbumPrefix, StringComparison.Ordinal))
            return AlbumPage(id[MusicServices.AlbumPrefix.Length..], 0);
        if (!NetEaseProvider.ValidId(id)) throw new InvalidDataException("QQ 音乐歌单编号无效");
        return new($"https://c.y.qq.com/qzone/fcg-bin/fcg_ucc_getcdinfo_byids_cp.fcg?type=1&json=1&utf8=1&onlysong=0&format=json&disstid={id}");
    }

    static Uri AlbumPage(string key, int offset)
    {
        string field = NetEaseProvider.ValidId(key) ? "albumid" : ValidMid(key) ? "albummid" :
            throw new InvalidDataException("QQ 音乐专辑编号无效");
        return new($"https://c.y.qq.com/v8/fcg-bin/fcg_v8_album_info_cp.fcg?{field}={key}&format=json&json=1&utf8=1&song_begin={offset}&song_num={PageSize}");
    }

    static string AlbumCover(string mid) => $"https://y.gtimg.cn/music/photo_new/T002R300x300M000{mid}.jpg";

    static void AddTrack(List<Song> songs, JsonElement track, string album = "", string? art = null)
    {
        string title = track.Str("songname");
        if (title.Length == 0) return;
        string artists = string.Join(" / ", track.Rows("singer").Select(x => x.Str("name")).Where(a => a.Length > 0));
        string key = track.Str("songmid");
        if (key.Length > 48 || !key.All(char.IsAsciiLetterOrDigit)) key = "";
        _ = long.TryParse(track.Str("addtime"), out long added);
        string name = track.Str("albumname");
        string albumMid = track.Str("albummid");
        if (art == null && ValidMid(albumMid)) art = AlbumCover(albumMid);
        songs.Add(new(title, artists, name.Length == 0 ? album : name, key, Art: art, AddedAt: added));
    }

    public Task<MixList> Parse(HttpClient client, string id, JsonElement root, CancellationToken ct, IProgress<ImportProgress>? progress)
    {
        if (id.StartsWith(MusicServices.AlbumPrefix, StringComparison.Ordinal))
            return ReadAlbum(client, id[MusicServices.AlbumPrefix.Length..], root, ct, progress);
        var list = root.Rows("cdlist").FirstOrDefault();
        string name = list.Str("dissname");
        int.TryParse(list.Str("songnum"), out var total);
        var songs = new List<Song>();
        foreach (var track in list.Rows("songlist"))
        {
            ct.ThrowIfCancellationRequested();
            AddTrack(songs, track);
        }
        if (songs.Count == 0 || name.Length == 0) throw new InvalidDataException("未读到曲目，请检查歌单是否公开且非空");
        return Task.FromResult(new MixList(MusicServices.QQ, id, name, Max(total, songs.Count), songs, Cover: list.Str("logo")));
    }

    async Task<MixList> ReadAlbum(HttpClient client, string key, JsonElement root, CancellationToken cancel, IProgress<ImportProgress>? progress)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var first = root.Field("data");
        string id = first.Str("id"), mid = first.Str("mid"), name = first.Str("name");
        if (!NetEaseProvider.ValidId(id) || name.Length == 0 || (key != id && key != mid))
            throw new InvalidDataException("未读到对应的 QQ 音乐专辑，请检查链接和公开状态");
        string? cover = ValidMid(mid) ? AlbumCover(mid) : null;
        var songs = new List<Song>();
        int offset = 0, total = 0;
        void Append(JsonElement page)
        {
            ct.ThrowIfCancellationRequested();
            var data = page.Field("data");
            if (page.Str("code") != "0" || data.Str("id") != id || data.Str("mid") != mid ||
                !int.TryParse(data.Str("song_begin"), out int start) || start != offset)
                throw new InvalidDataException("QQ 音乐返回的专辑或曲序有变化，请重新预览");
            int.TryParse(data.Str("total_song_num"), out int declared);
            int.TryParse(data.Str("total"), out int count);
            total = Max(total, Max(declared, count));
            // QQ returns the disc sequence. Count rows consumed, including unavailable tracks,
            // so a missing title never repeats or shifts the next page.
            foreach (var track in data.Rows("list"))
            {
                ct.ThrowIfCancellationRequested();
                offset++;
                AddTrack(songs, track, name, cover);
            }
            total = Max(total, offset);
            progress?.Report(new(total, offset, total, ByTrack: true));
        }
        Append(root);
        for (int page = 1; offset > 0 && offset < total && page < 100; page++)
        {
            int previous = offset;
            var bytes = await scheduler.ReadJson(client, AlbumPage(id, offset), MusicServices.QQ, RequestType.PublicCatalog, ct).ConfigureAwait(false);
            using var next = JsonDocument.Parse(bytes);
            Append(next.RootElement);
            if (offset == previous) break;
        }
        if (songs.Count == 0) throw new InvalidDataException("这张专辑暂时没有可读取的公开曲目");
        return new(MusicServices.QQ, MusicServices.AlbumPrefix + id, name, total, songs, Cover: cover);
    }
}
