using NAudio.Wave;
using System.Threading;

namespace SonnyWave;

internal sealed record LoadedTrack(WaveStream Audio, string Title, string Artist, BitmapSource? Art,
    int BufferedBytes = 0, Func<CancellationToken, Task<BitmapSource?>>? LocalCover = null);

internal interface ITrackProvider
{
    Task<LoadedTrack> OpenFile(string? file, CancellationToken ct);
    Task<LoadedTrack?> OpenSong(Song song, MusicAccount? account, CancellationToken ct);
    Task<BitmapSource?> Picture(Song song, CancellationToken ct);
}

internal sealed class TrackProvider(IOnlineAudio online) : ITrackProvider
{
    // One short-lived, single-use grant. No track data is downloaded ahead of time.
    sealed record Pending(string SongId, MusicAccount? Owner, string? Profile, Uri Address, long Until);
    internal readonly LocalArtwork LocalCovers = new();
    Pending? prepared;
    CancellationTokenSource? pending;
    internal void Forget()
    {
        pending?.Cancel();
        pending = null;
        Interlocked.Exchange(ref prepared, null);
    }

    internal async Task Prepare(Song song, MusicAccount? account)
    {
        if (online is not NetEaseProvider net || !song.Cloud || song.File != null || !NetworkRecovery.Online) return;
        Forget();
        using var task = pending = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var art = net.Picture(song, task.Token);
            var grant = await net.Grant(song, account, task.Token, true);
            if (grant != null && pending == task && !task.IsCancellationRequested && account is not { Verified: false })
                Interlocked.Exchange(ref prepared, new Pending(song.Id, account, account?.ProfileKey, grant, Environment.TickCount64 + 26000));
            await art;
        }
        catch (Exception) { /* Optional preparation never changes current playback. */ }
        finally { if (pending == task) pending = null; }
    }

    public Task<LoadedTrack> OpenFile(string? file, CancellationToken ct) => Task.Run(() =>
    {
        if (file == null) return new LoadedTrack(new SeaGlass(), "Sea Glass", "Sonny wave", null);
        var (title, artist, picture) = Artwork.Metadata(file);
        ct.ThrowIfCancellationRequested();
        return new LoadedTrack(new AudioFileReader(file), title, artist, null,
            LocalCover: token => LocalCovers.Load(file, picture, token));
    }, ct);

    public async Task<LoadedTrack?> OpenSong(Song song, MusicAccount? account, CancellationToken ct)
    {
        if (song.File is string path)
        {
            if (!song.Cloud && !song.QQ)
            {
                if (!File.Exists(path)) throw new FileNotFoundException();
                return await OpenFile(path, ct).ConfigureAwait(false);
            }
            if (File.Exists(path))
            {
                try { return await OpenFile(path, ct).ConfigureAwait(false); }
                catch (Exception) when (!ct.IsCancellationRequested) { /* Fall back to the permitted online version. */ }
            }
        }
        if (!song.Cloud) return null;
        var item = Interlocked.Exchange(ref prepared, null);
        var address = item != null && item.SongId == song.Id && item.Owner == account && item.Profile == account?.ProfileKey &&
            item.Until > Environment.TickCount64 && account is not { Verified: false } ? item.Address : null;
        var bytes = online is NetEaseProvider net ? await net.ReadAudio(song, ct, account, address).ConfigureAwait(false) :
            await online.Audio(song, ct, account).ConfigureAwait(false);
        if (bytes == null) return null;
        return await Task.Run(() => new LoadedTrack(new Mp3FileReader(new MemoryStream(bytes, false)),
            song.Title, song.Artist, null, bytes.Length), ct).ConfigureAwait(false);
    }

    public Task<BitmapSource?> Picture(Song song, CancellationToken ct) =>
        song.QQ && online is NetEaseProvider provider
            ? provider.Thumbnail(new MixList(MusicServices.QQ, "", "", 0, [], Cover: song.Art), ct)
            : online.Picture(song, ct);
}
