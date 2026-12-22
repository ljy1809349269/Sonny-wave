using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using SessionStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace SonnyWave;

internal sealed class WindowsMediaLink : ITransport
{
    internal Action? Changed;
    internal Action<string>? Feedback;
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public BitmapSource? Cover { get; private set; }
    readonly MediaTimeline clock = new();
    public double Duration => clock.Duration;
    public double Seconds => clock.At(DateTimeOffset.UtcNow);
    public PlaybackStatus Status => new(Disconnected ? PlaybackMode.Disconnected
        : Remote == null ? PlaybackMode.Waiting : PlaybackMode.Connected,
        clock.Playing ? TransportState.Playing : Remote == null || Disconnected ? TransportState.Idle : TransportState.Paused);

    internal async Task PauseMusic()
    {
        var session = Remote;
        if (session == null || MediaSourceInfo.Identify(SourceId ?? "") == MusicApp.Other) return;
        try
        {
            var state = session.GetPlaybackInfo();
            if (state.PlaybackStatus != SessionStatus.Playing) return;
            if (state.Controls.IsPauseEnabled && await session.TryPauseAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))) return;
        }
        catch (Exception) { }
        if (Remote == null) Feedback?.Invoke("原播放器未响应 · 请手动暂停");
    }
    public Task Toggle() => Command(s =>
    {
        var state = s.GetPlaybackInfo();
        bool playing = state.PlaybackStatus == SessionStatus.Playing;
        if (playing && state.Controls.IsPauseEnabled) return s.TryPauseAsync().AsTask();
        if (!playing && state.Controls.IsPlayEnabled) return s.TryPlayAsync().AsTask();
        return s.TryTogglePlayPauseAsync().AsTask();
    });
    public Task Skip(int direction) => Command(s => direction > 0 ? s.TrySkipNextAsync().AsTask() : s.TrySkipPreviousAsync().AsTask());
    public Task Seek(double fraction)
    {
        if (Duration <= 0 || !double.IsFinite(fraction)) { Feedback?.Invoke("播放器未提供进度"); return Task.CompletedTask; }
        var target = TimeSpan.FromSeconds(Clamp(fraction, 0, .999) * Duration);
        return Command(s => s.TryChangePlaybackPositionAsync(target.Ticks).AsTask());
    }

    public Session? Remote { get; private set; }
    internal bool Disconnected { get; private set; }
    internal string? SourceId { get; private set; }
    Manager? manager;
    string? remoteKey;
    int sessionEpoch, fetching = -1, coverRevision;
    long nextArtRetry;
    public async Task<Session[]> Sessions()
    {
        try { manager ??= await Manager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4)); return manager.GetSessions().ToArray(); }
        catch { manager = null; return []; }
    }
    internal void Reset()
    {
        sessionEpoch++; coverRevision++; Title = Artist = ""; Cover = null; Remote = null; SourceId = null; remoteKey = null;
        Disconnected = false; clock.Clear();
    }
    internal void WaitFor(string label, string detail)
    {
        if (Remote == null && Title == label && Artist == detail) return;
        Reset(); Title = label; Artist = detail; Cover = null; Changed?.Invoke();
    }
    public void Link(Session s)
    {
        string id;
        try { id = s.SourceAppUserModelId; } catch { return; }
        Reset();
        Remote = s; SourceId = id; Title = "正在联动"; Artist = MediaSourceInfo.Name(MediaSourceInfo.Identify(id)); Cover = null;
        Changed?.Invoke(); _ = Refresh();
    }
    async Task Command(Func<Session, Task<bool>> fn)
    {
        if (Remote == null) { Feedback?.Invoke("请先在音乐客户端播放一首歌"); return; }
        var version = sessionEpoch;
        try
        {
            var sent = await fn(Remote).WaitAsync(TimeSpan.FromSeconds(3));
            if (version != sessionEpoch) return;
            if (!sent) Feedback?.Invoke("当前播放器不支持此操作");
            await Refresh();
        }
        catch { if (version == sessionEpoch) Feedback?.Invoke("未收到播放器响应"); }
    }
    public async Task Refresh()
    {
        var s = Remote;
        int epoch = sessionEpoch;
        if (s == null || fetching == epoch) return;
        fetching = epoch;
        try
        {
            var p = await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
            if (epoch != sessionEpoch || Remote != s) return;
            var state = s.GetPlaybackInfo();
            var timeline = s.GetTimelineProperties();
            if (state.PlaybackStatus == SessionStatus.Closed) throw new InvalidOperationException();
            Disconnected = false;
            clock.Update(state.PlaybackStatus == SessionStatus.Playing, timeline.Position.TotalSeconds,
                timeline.EndTime.TotalSeconds, timeline.LastUpdatedTime, DateTimeOffset.UtcNow);
            string key = p.Title + "\n" + p.Artist + "\n" + p.AlbumTitle;
            if (remoteKey != key)
            {
                remoteKey = key;
                Title = string.IsNullOrWhiteSpace(p.Title) ? "当前媒体" : p.Title;
                Artist = string.IsNullOrWhiteSpace(p.Artist) ? MediaSourceInfo.Name(MediaSourceInfo.Identify(SourceId ?? "")) : p.Artist;
                Cover = null; coverRevision++; nextArtRetry = 0;
            }
            if (Cover == null && p.Thumbnail != null && Environment.TickCount64 >= nextArtRetry)
            {
                nextArtRetry = Environment.TickCount64 + 5000;
                _ = ReadThumbnail(p.Thumbnail, ++coverRevision);
            }
            if (epoch == sessionEpoch && Remote == s) Changed?.Invoke();
        }
        catch
        {
            if (epoch == sessionEpoch && Remote == s) { coverRevision++; Cover = null; clock.Clear(); Disconnected = true; remoteKey = null; Changed?.Invoke(); }
        }
        finally { if (fetching == epoch) fetching = -1; }
    }
    // A slow thumbnail must not block title/status refreshes on fast skips.
    async Task ReadThumbnail(Windows.Storage.Streams.IRandomAccessStreamReference source, int version)
    {
        try
        {
            using var data = await source.OpenReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
            if (version != coverRevision || data.Size > 10 * 1024 * 1024) return;
            using var image = data.AsStreamForRead();
            var decoded = await Task.Run(() => Artwork.Decode(image));
            if (version == coverRevision) { Cover = decoded; Changed?.Invoke(); }
        }
        catch { /* The client may not publish a usable cover. */ }
    }
}
