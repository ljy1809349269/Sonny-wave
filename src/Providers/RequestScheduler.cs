using System.Net;
using System.Net.Http;
using System.Threading;

namespace SonnyWave;

internal enum RequestType { PublicCatalog, AccountCheck, Prefetch, Artwork, Playback }

// Reserve capacity for the foreground player, even during a large import. Authentication,
// rights and audio never enter the public request table or its retry policy.
internal sealed class RequestScheduler
{
    readonly SemaphoreSlim all = new(4, 4);
    readonly SemaphoreSlim background = new(2, 2);
    readonly SemaphoreSlim nonAudio = new(3, 3);
    readonly SharedRequest<(HttpClient, Uri), byte[]> shared = new();

    internal async Task<T> Run<T>(RequestType kind, Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        bool low = kind is RequestType.PublicCatalog or RequestType.AccountCheck or RequestType.Prefetch;
        bool limited = kind != RequestType.Playback;
        if (low) await background.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (limited) await nonAudio.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await all.WaitAsync(ct).ConfigureAwait(false);
                try { return await call(ct).ConfigureAwait(false); }
                finally { all.Release(); }
            }
            finally { if (limited) nonAudio.Release(); }
        }
        finally { if (low) background.Release(); }
    }

    internal Task<byte[]> ReadJson(HttpClient client, Uri uri, string service, RequestType kind, CancellationToken ct)
    {
        async Task<byte[]> Download(CancellationToken token)
        {
            return await Run(kind, async cancel =>
            {
                using var req = MusicHttp.Get(uri, service);
                using var response = await client.SendAsync(req, cancel).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }
        if (kind != RequestType.PublicCatalog) return Download(ct);
        return shared.Run((client, uri), async token =>
        {
            try { return await Download(token).ConfigureAwait(false); }
            catch (HttpRequestException e) when (NetworkRecovery.Transient(e))
            {
                await Task.Delay(250, token).ConfigureAwait(false);
                return await Download(token).ConfigureAwait(false);
            }
        }, ct);
    }
}
