using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Text.RegularExpressions;
namespace SonnyWave;

internal sealed partial class NetEaseProvider(RequestScheduler scheduler) : IPlaylistSource, IOnlineAudio, IAccountRights
{
    const string Net = MusicServices.Net;
    internal ArtworkCache Covers { get; } = new();
    public Uri Endpoint(string id) => new($"https://music.163.com/api/v6/playlist/detail?id={id}&n=10000");
    public async Task<MixList> Parse(HttpClient client, string id, JsonElement root, CancellationToken ct, IProgress<ImportProgress>? progress)
    {
        var list = root.Field("playlist");
        var ids = list.Rows("trackIds").Select(x => x.Str("id")).Where(ValidId).ToArray();
        if (ids.Length > 0) return await Expand(client, id, list, ids, ct, progress).ConfigureAwait(false);
        string name = list.Str("name");
        int.TryParse(list.Str("trackCount"), out var total);
        var songs = new List<Song>();
        foreach (var item in list.Rows("tracks"))
        {
            ct.ThrowIfCancellationRequested();
            if (item.Str("name").Length == 0) continue;
            var song = ReadSong(item, true);
            songs.Add(ValidId(song.Id) ? song : song with { Id = "" });
        }
        if (songs.Count == 0 || name.Length == 0) throw new InvalidDataException("未读到曲目，请检查歌单是否公开且非空");
        return new(Net, id, name, Max(total, songs.Count), songs, Cover: list.Str("coverImgUrl"));
    }
    internal static bool ValidId(string id) => Regex.IsMatch(id, @"\A[1-9][0-9]{0,18}\z");
    static string Batch(IEnumerable<string> ids) => Uri.EscapeDataString("[" + string.Join(",", ids) + "]");
    async Task<JsonDocument> Query(HttpClient client, string path, CancellationToken ct, RequestType kind = RequestType.PublicCatalog)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var address = new Uri("https://music.163.com/api/" + path);
        var data = JsonDocument.Parse(await scheduler.ReadJson(client, address, Net, kind, deadline.Token).ConfigureAwait(false));
        if (data.RootElement.Str("code") == "200") return data;
        data.Dispose(); throw new InvalidDataException("网易云暂时无法返回完整曲目");
    }
    static bool MediaUri(string? value, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || !u.IsDefaultPort || u.UserInfo.Length > 0 ||
            u.Scheme is not ("http" or "https") || !u.IdnHost.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase)) return false;
        uri = new UriBuilder(u) { Scheme = "https", Port = -1 }.Uri;
        return true;
    }
    // Keep short-lived URLs in memory only. Respect the public playback decision for each song.
    async Task<Dictionary<string, Uri?>> Sources(HttpClient client, string[] ids, CancellationToken ct, RequestType kind = RequestType.PublicCatalog)
    {
        using var doc = await Query(client, "song/enhance/player/url?ids=" + Batch(ids) + "&br=128000", ct, kind).ConfigureAwait(false);
        var result = new Dictionary<string, Uri?>();
        foreach (var row in doc.RootElement.Rows("data"))
        {
            string key = row.Str("id");
            bool full = row.Str("code") == "200" && row.Str("type") == "mp3" &&
                row.Field("freeTrialInfo").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
            result[key] = full && MediaUri(row.Field("url").ValueKind == JsonValueKind.String ? row.Field("url").GetString() : null, out var u) ? u : null;
        }
        return result;
    }
    async Task<MixList> Expand(HttpClient client, string id, JsonElement list, string[] ids, CancellationToken cancel, IProgress<ImportProgress>? progress)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        string name = list.Str("name");
        if (name.Length == 0 || ids.Length > 20000) throw new InvalidDataException("歌单信息异常");
        int.TryParse(list.Str("trackCount"), out int total);
        var tracks = new Dictionary<string, Song>();
        foreach (var item in list.Rows("tracks"))
        {
            string k = item.Str("id");
            if (ValidId(k) && item.Str("name") != "") tracks[k] = ReadSong(item, true);
        }
        // Two independent streams, at most one metadata and one playback request in flight.
        // Merge only after both finish. Neither task mutates the other's dictionary.
        var unique = ids.Distinct().ToArray();
        var details = unique.Where(x => !tracks.ContainsKey(x)).Chunk(180).ToArray();
        var checks = unique.Chunk(150).ToArray();
        var availability = new Dictionary<string, bool>();
        int complete = 0;
        void Report(int n) => progress?.Report(new ImportProgress(ids.Length, n, details.Length + checks.Length));
        Report(0);
        async Task Metadata()
        {
            try
            {
                foreach (var batch in details)
                {
                    using var doc = await Query(client, "song/detail/?ids=" + Batch(batch), ct).ConfigureAwait(false);
                    foreach (var item in doc.RootElement.Rows("songs"))
                    {
                        string k = item.Str("id");
                        if (ValidId(k) && item.Str("name") != "") tracks[k] = ReadSong(item, false);
                    }
                    Report(Interlocked.Increment(ref complete));
                }
            }
            catch { timeout.Cancel(); throw; }
        }
        async Task CheckAvailable()
        {
            int failures = 0;
            foreach (var batch in checks)
            {
                try
                {
                    var sources = await Sources(client, batch, ct).ConfigureAwait(false);
                    foreach (var (k, url) in sources) availability[k] = url != null;
                    failures = 0;
                }
                catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
                {
                    // Don't mislabel a failed request as a denial. Leave unknown songs playable on demand.
                    if (++failures >= 2 || e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }) break;
                }
                Report(Interlocked.Increment(ref complete));
            }
        }
        await Task.WhenAll(Metadata(), CheckAvailable()).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        foreach (var (k, allowed) in availability)
            if (tracks.TryGetValue(k, out var song)) tracks[k] = song with { Online = allowed };
        // API results need not follow playlist order. Preserve duplicates and their positions.
        var added = list.Rows("trackIds").Where(x => ValidId(x.Str("id")))
            .Select(x => long.TryParse(x.Str("at"), out long ms) ? ms / 1000 : 0).ToArray();
        var ordered = ids.Select((k, index) => tracks.TryGetValue(k, out var song) ?
            song with { AddedAt = added.ElementAtOrDefault(index) } : null).OfType<Song>().ToList();
        if (ordered.Count == 0) throw new InvalidDataException("没有可读取的曲目");
        return new(Net, id, name, Max(ids.Length, total), ordered, Cover: list.Str("coverImgUrl"));
    }
    internal Task<List<Song>> HeartTitles(string[] ids, CancellationToken ct)
    {
        if (ids.Length is 0 or > 160 || !ids.All(ValidId)) throw new InvalidDataException();
        return MusicHttp.Public(Net, async client =>
        {
            using var doc = await Query(client, "song/detail/?ids=" + Batch(ids), ct, RequestType.AccountCheck).ConfigureAwait(false);
            return doc.RootElement.Rows("songs").Where(x => ids.Contains(x.Str("id")) && x.Str("name") != "")
                .Select(x => ReadSong(x, false)).ToList();
        });
    }

    static Song ReadSong(JsonElement item, bool compact)
    {
        var album = item.Field(compact ? "al" : "album");
        string artist = string.Join(" / ", item.Rows(compact ? "ar" : "artists").Select(x => x.Str("name")).Where(x => x != ""));
        return new(item.Str("name"), artist, album.Str("name"), item.Str("id"), Art: album.Str("picUrl"), Cloud: true);
    }
    static async Task<byte[]> Media(HttpClient client, Uri address, int limit, CancellationToken ct, string service = Net)
    {
        for (int step = 0; step < 4; step++)
        {
            using var request = MusicHttp.Get(address, service);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri next &&
                MediaUri(new Uri(address, next).AbsoluteUri, out var destination)) { address = destination; continue; }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("媒体文件过大");
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long length)
            {
                var exact = new byte[(int)length];
                await stream.ReadExactlyAsync(exact.AsMemory(), ct).ConfigureAwait(false);
                return exact;
            }
            using var buffer = new MemoryStream();
            byte[] block = new byte[65536];
            int n;
            while ((n = await stream.ReadAsync(block, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + n > limit) throw new InvalidDataException("媒体文件过大");
                buffer.Write(block, 0, n);
            }
            return buffer.ToArray();
        }
        throw new InvalidDataException("媒体地址无效");
    }
    public async Task<Dictionary<string, bool>> Rights(MusicAccount account, IEnumerable<Song> songs, IProgress<(int, int)>? progress, CancellationToken ct)
    {
        if (!account.Verified) throw new InvalidOperationException();
        var ids = songs.Where(x => x.Cloud && ValidId(x.Id)).Select(x => x.Id).Distinct().ToArray();
        var result = new Dictionary<string, bool>();
        foreach (var batch in ids.Chunk(150))
        {
            ct.ThrowIfCancellationRequested();
            var map = await account.Send(c => Sources(c, batch, ct, RequestType.AccountCheck)).ConfigureAwait(false);
            foreach (var id in batch) if (map.TryGetValue(id, out var address)) result[id] = address != null;
            progress?.Report((result.Count, ids.Length));
        }
        return result;
    }
    internal async Task<Uri?> Grant(Song song, MusicAccount? account, CancellationToken ct, bool prefetch)
    {
        if (!ValidId(song.Id) || account is { Verified: false }) return null;
        Task<Dictionary<string, Uri?>> Lookup(HttpClient client) =>
            Sources(client, [song.Id], ct, prefetch ? RequestType.Prefetch : RequestType.Playback);
        var urls = account != null ? await account.Send(Lookup).ConfigureAwait(false) :
            await MusicHttp.Public(Net, Lookup).ConfigureAwait(false);
        if (account is { Verified: false }) return null;
        return urls.GetValueOrDefault(song.Id);
    }
    public Task<byte[]?> Audio(Song song, CancellationToken ct, MusicAccount? account = null) =>
        ReadAudio(song, ct, account, null);

    internal Task<byte[]?> ReadAudio(Song song, CancellationToken ct, MusicAccount? account, Uri? prepared)
    {
        // Even a prepared address still uses a cookie-free client for media.
        return NetworkRecovery.Download(() => Grant(song, account, ct, false),
            url => scheduler.Run(RequestType.Playback,
                token => MusicHttp.Public(Net, client => Media(client, url, 48 * 1024 * 1024, token)), ct), ct, prepared);
    }

    internal async Task<BitmapSource?> Avatar(string? address, CancellationToken ct)
    {
        if (!MediaUri(address, out var url)) return null;
        var link = new UriBuilder(url) { Query = "param=96y96" }.Uri;
        var bytes = await scheduler.Run(RequestType.Artwork,
            token => MusicHttp.Public(Net, c => Media(c, link, 1024 * 1024, token)), ct).ConfigureAwait(false);
        return await Task.Run(() => { using var input = new MemoryStream(bytes, false); return Artwork.Decode(input, 96); }, ct).ConfigureAwait(false);
    }
    internal async Task<BitmapSource?> Thumbnail(MixList list, CancellationToken ct)
    {
        try
        {
            if (list.Service == MusicServices.Net)
            {
                string? address = MediaUri(list.Cover, out _) ? list.Cover : list.Songs.FirstOrDefault(x => x.Art?.Length > 0)?.Art;
                if (!MediaUri(address, out var raw)) return null;
                var art = new UriBuilder(raw) { Query = "param=128y128" }.Uri;
                return await Covers.Load(art, token => scheduler.Run(RequestType.Prefetch,
                    c => MusicHttp.Public(Net, h => Media(h, art, 2 * 1024 * 1024, c)), token), ct, 128).ConfigureAwait(false);
            }
            if (!Uri.TryCreate(list.Cover, UriKind.Absolute, out var input) || input.Scheme is not ("http" or "https") ||
                input.UserInfo.Length != 0 || !input.IsDefaultPort ||
                input.IdnHost is not ("y.gtimg.cn" or "p.qpic.cn" or "qpic.y.qq.com" or "y.qq.com")) return null;
            var cover = new UriBuilder(input) { Scheme = "https", Port = -1 }.Uri;
            return await Covers.Load(cover, token => scheduler.Run(RequestType.Prefetch,
                c => MusicHttp.Public(MusicServices.QQ, h => Media(h, cover, 2 * 1024 * 1024, c, MusicServices.QQ)), token), ct, 128).ConfigureAwait(false);
        }
        catch { return null; }
    }
    public async Task<BitmapSource?> Picture(Song song, CancellationToken ct)
    {
        try
        {
            if (!MediaUri(song.Art, out var url)) return null;
            var cover = new UriBuilder(url) { Query = "param=520y520" }.Uri;
            return await Covers.Load(cover, token => scheduler.Run(RequestType.Artwork,
                cancel => MusicHttp.Public(Net, client => Media(client, cover, 5 * 1024 * 1024, cancel)), token), ct).ConfigureAwait(false);
        }
        catch (Exception) { return null; }
    }
}
