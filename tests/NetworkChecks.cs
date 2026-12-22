using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SonnyWave;

internal static class NetworkChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("OK " + message);
    }
    static async Task Cancelled(Task action)
    {
        try { await action.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Expected cancellation");
    }

    sealed class HttpStub(Func<int, CancellationToken, Task<HttpStatusCode>> send) : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int n = Interlocked.Increment(ref Calls);
            return new HttpResponseMessage(await send(n, ct))
                { Content = new StringContent("""{"playlist":{"name":"test","trackCount":1,"tracks":[{"name":"mock","id":10}]}}""") };
        }
    }

    public static async Task Run(Widget w)
    {
        const string url = "https://music.163.com/playlist?id=45";
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var stub = new HttpStub(async (_, token) => { await gate.Task.WaitAsync(token); return HttpStatusCode.OK; });
        using var http = new HttpClient(stub);
        var first = PlaylistLinks.Read(url, stop.Token, http);
        var second = PlaylistLinks.Read(url, default, http);
        stop.Cancel();
        await Cancelled(first);
        gate.SetResult();
        Check((await second).Songs.Count == 1 && stub.Calls == 1, "identical reads share one request and allow independent cancellation");

        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stub = new HttpStub(async (_, token) =>
        {
            using var registration = token.Register(() => aborted.TrySetResult());
            await Task.Delay(12000, token);
            return HttpStatusCode.OK;
        });
        using var endpoint = new HttpClient(stub);
        using var both = new CancellationTokenSource();
        var a = PlaylistLinks.Read(url, both.Token, endpoint);
        var b = PlaylistLinks.Read(url, both.Token, endpoint);
        both.Cancel();
        await Cancelled(a); await Cancelled(b);
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(stub.Calls == 1, "last observer cancels in-flight transfer");

        var retry = new HttpStub((n, _) => Task.FromResult(n == 1 ? HttpStatusCode.BadGateway : HttpStatusCode.OK));
        using var transient = new HttpClient(retry);
        Check((await PlaylistLinks.Read(url, default, transient)).Total == 1 && retry.Calls == 2, "transient public error retries once");
        foreach (var code in new[] { HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests })
        {
            var blocked = new HttpStub((_, _) => Task.FromResult(code));
            using var denied = new HttpClient(blocked);
            try { await PlaylistLinks.Read(url, default, denied); throw new Exception("unexpected success"); }
            catch (HttpRequestException e) { Check(e.StatusCode == code && blocked.Calls == 1, "no retry for " + code); }
        }

        int grants = 0, downloads = 0;
        Task<Uri?> Grant() { grants++; return Task.FromResult<Uri?>(new Uri("https://fixture.invalid/new")); }
        Task<byte[]> Read(Uri address)
        {
            downloads++;
            if (address.AbsolutePath == "/expired") throw new HttpRequestException(null, null, HttpStatusCode.Gone);
            return Task.FromResult(new byte[] { 42 });
        }
        var renewed = await NetworkRecovery.Download(Grant, Read, default, new Uri("https://fixture.invalid/expired"));
        Check(renewed?[0] == 42 && grants == 1 && downloads == 2, "expired link revalidated once with a new grant");
        var deniedMedia = await NetworkRecovery.Download(() => Task.FromResult<Uri?>(null), Read, default);
        Check(deniedMedia == null && downloads == 2, "denied grant never reads media");
        int attempts = 0;
        var recovered = await NetworkRecovery.Download(Grant, u => ++attempts == 1 ? throw new HttpRequestException("offline") : Read(u), default);
        Check(recovered?[0] == 42 && attempts == 2, "one bounded transient playback retry");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Cancelled(NetworkRecovery.Download(Grant, Read, cancelled.Token));
        Check(attempts == 2 && downloads == 3, "user cancellation stops media retries");
        var scheduler = new RequestScheduler();
        var wait = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = Enumerable.Range(0, 9).Select(_ => scheduler.Run(RequestType.PublicCatalog, _ => wait.Task, default)).ToList();
        busy.Add(scheduler.Run(RequestType.Artwork, _ => wait.Task, default));
        using var queued = new CancellationTokenSource();
        var waiting = scheduler.Run(RequestType.PublicCatalog, _ => Task.FromResult(0), queued.Token);
        queued.Cancel();
        await Cancelled(waiting);
        var quick = await scheduler.Run(RequestType.Playback, _ => Task.FromResult(42), default).WaitAsync(TimeSpan.FromSeconds(1));
        Check(quick == 42 && busy.All(t => !t.IsCompleted), "playback capacity reserved during import and artwork download");
        wait.SetResult(1); await Task.WhenAll(busy);

        var cache = new ArtworkCache(countLimit: 2);
        byte[] data = File.ReadAllBytes("assets/SeaGlass.png");
        int calls = 0;
        Task<byte[]> Cover(CancellationToken _) { calls++; return Task.FromResult(data); }
        static Uri Link(int key) => new($"https://fixture.invalid/{key}");
        var images = await Task.WhenAll(cache.Load(Link(1), Cover, default), cache.Load(Link(1), Cover, default));
        Check(calls == 1 && images[0].IsFrozen && images[0] == images[1], "one decoder for repeated cover");
        await cache.Load(Link(2), Cover, default);
        await cache.Load(Link(1), Cover, default);
        await cache.Load(Link(3), Cover, default);
        await cache.Load(Link(2), Cover, default);
        Check(calls == 4 && cache.Count == 2 && cache.Bytes <= 16 * 1024 * 1024, "cover LRU bounded by bytes and count");
        var late = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var artwork = cache.Load(Link(4), _ => late.Task, default);
        cache.Clear(); late.SetResult(data); await artwork;
        Check(cache.Count == 0 && cache.Bytes == 0, "clear wins over late cover download");
        var tiny = new ArtworkCache(limit: 128);
        await tiny.Load(Link(5), Cover, default);
        Check(tiny.Bytes == 0, "oversize image is not retained");
        string path = Path.GetFullPath(Path.Combine(".check", "cover-" + Guid.NewGuid().ToString("N")));
        var disk = new CoverStore(path, data.Length + 1);
        var files = new ArtworkCache { Disk = disk };
        calls = 0;
        await files.Load(Link(1), Cover, default);
        files.Clear();
        await files.Load(Link(1), Cover, default);
        Check(calls == 1 && disk.Size() == data.Length, "valid public cover reused after memory eviction");
        await files.Load(Link(2), Cover, default);
        Check(calls == 2 && disk.Size() == data.Length, "disk cache capped");
        string cachePath = Path.Combine(path, "Cache", "Covers");
        File.SetLastWriteTimeUtc(Directory.GetFiles(cachePath).Single(), DateTime.UtcNow.AddDays(-16));
        disk.Trim();
        Check(disk.Size() == 0, "expired artwork removed");
        var marker = Path.Combine(cachePath, "keep.cover");
        File.WriteAllText(marker, "unrelated");
        disk.Save(Link(3), data, disk.Epoch);
        int previous = disk.Epoch;
        disk.Trim(true);
        disk.Save(Link(4), data, previous);
        Check(disk.Size() == 0 && File.ReadAllText(marker) == "unrelated" && !Directory.EnumerateFiles(cachePath).Skip(1).Any(),
            "clear does not touch unrelated files and prevents old writes");
    }
}
