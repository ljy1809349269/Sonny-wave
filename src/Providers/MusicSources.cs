using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace SonnyWave;

// Capabilities are separate contracts. Importing a playlist does not grant audio access.
internal interface IPlaylistSource
{
    Uri Endpoint(string id);
    Task<MixList> Parse(HttpClient client, string id, JsonElement root, CancellationToken ct, IProgress<ImportProgress>? progress);
}

internal interface IOnlineAudio
{
    Task<byte[]?> Audio(Song song, CancellationToken ct, MusicAccount? account = null);
    Task<BitmapSource?> Picture(Song song, CancellationToken ct);
}

internal interface IAccountRights
{
    Task<Dictionary<string, bool>> Rights(MusicAccount account, IEnumerable<Song> songs, IProgress<(int, int)>? progress, CancellationToken ct);
}

internal sealed class MusicSources
{
    internal static readonly MusicSources Shared = new();
    readonly RequestScheduler scheduler = new();
    internal readonly NetEaseProvider NetEase;
    readonly QQMusicProvider qq;

    internal MusicSources()
    {
        NetEase = new(scheduler);
        qq = new(scheduler);
    }

    internal Task<MixList> Read(string text, CancellationToken ct, HttpClient? client = null, IProgress<ImportProgress>? progress = null)
    {
        var link = PlaylistLinks.Extract(text);
        string service = PlaylistLinks.Service(link);
        Task<MixList> ReadUsing(HttpClient http) => Fetch(link, service, http, ct, progress);
        return client != null ? ReadUsing(client) : MusicHttp.Public(service, ReadUsing);
    }

    async Task<MixList> Fetch(Uri uri, string service, HttpClient client, CancellationToken cancel, IProgress<ImportProgress>? progress)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(TimeSpan.FromSeconds(22));
        var ct = time.Token;
        IPlaylistSource provider = service switch
        {
            MusicServices.Net => NetEase,
            MusicServices.QQ => qq,
            _ => throw new InvalidDataException(PlaylistLinks.Help)
        };
        for (int i = 0; i < 6; i++)
        {
            if (PlaylistLinks.Service(uri) != service) throw new InvalidDataException(PlaylistLinks.Help);
            string? id = PlaylistLinks.ParseId(uri);
            if (id != null)
            {
                var bytes = await scheduler.ReadJson(client, provider.Endpoint(id), service, RequestType.PublicCatalog, ct).ConfigureAwait(false);
                using var data = JsonDocument.Parse(bytes);
                return await provider.Parse(client, id, data.RootElement, cancel, progress).ConfigureAwait(false);
            }
            if (!PlaylistLinks.Short(uri, service)) throw new InvalidDataException(PlaylistLinks.Unsupported(uri, service));
            uri = new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
            var next = await scheduler.Run(RequestType.PublicCatalog, async token =>
            {
                using var hop = MusicHttp.Get(uri, service);
                using var redirect = await client.SendAsync(hop, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                return (int)redirect.StatusCode is >= 301 and < 400 ? redirect.Headers.Location : null;
            }, ct).ConfigureAwait(false);
            if (next == null) break;
            uri = new Uri(uri, next);
        }
        throw new InvalidDataException("分享链接未能展开，请重新复制公开页面的链接");
    }
}
