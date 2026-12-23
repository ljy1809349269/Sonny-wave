using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace SonnyWave;

internal interface ITransport
{
    string Title { get; }
    string Artist { get; }
    BitmapSource? Cover { get; }
    PlaybackStatus Status { get; }
    double Duration { get; }
    double Seconds { get; }
    Task Toggle();
    Task Skip(int direction);
    Task Seek(double fraction);
}

// One owner for mode transitions. The independent transport is paused in place, not
// copied into the Windows session or reset whenever an external player disappears.
internal sealed partial class Player : IDisposable
{
    readonly IndependentPlayback local;
    readonly WindowsMediaLink external = new();
    ITransport Current => Linked ? external : local;
    internal Player(Action<Action> post, ITrackProvider? provider = null)
    {
        local = new IndependentPlayback(new AudioOutput(post), provider ?? new TrackProvider(MusicSources.Shared.NetEase));
        local.Changed = () => { if (!Linked) Changed?.Invoke(); };
        external.Changed = () => { if (Linked) Changed?.Invoke(); };
        local.Feedback = external.Feedback = message => Feedback?.Invoke(message);
    }

    internal bool PauseOnReturn;
    internal void UseQQ(IQQPlayback player) => local.UseQQ(player);
    internal bool PlayingQQ => !Linked && local.UsingQQ;
    internal void PauseForQQLogout() => local.PauseForQQLogout();
    internal void ClearPreparation() => local.ClearPreparation();
    internal bool RecoverOutput() => local.RecoverOutput();
    internal void CancelRecovery() => local.CancelRecovery();
    internal Task Reconnect(long? now = null) => Linked ? Task.CompletedTask : local.Reconnect(now ?? Environment.TickCount64);
    internal Func<Task>? RequestAccess;
    internal long CommandVersion { get; private set; }
    internal void PrepareNext() { if (!Linked) local.PrepareNext(); }
    internal Action<string>? Feedback;
    internal Action? Changed;
    internal string SourceLabel
    {
        get
        {
            if (Linked) return Remote == null || Disconnected ? "等待播放器连接" :
                MediaSourceInfo.Name(MediaSourceInfo.Identify(SourceId ?? "")) + " · 联动中";
            if (WaitingForRights) return "网易云音乐 · 等待授权";
            if (PlayingQQ || CurrentCloud is { QQ: true, File: null }) return "QQ 音乐 · 独立播放";
            if (BufferedBytes > 0) return "网易云音乐 · 独立播放 · MP3";
            var path = CurrentCloud?.File ?? (CurrentCloud == null && (uint)Index < Files.Count ? Files[Index] : null);
            if (path != null) return "本地音乐 · " + Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            return CurrentCloud != null ? "网易云音乐 · 独立播放" : "Sonny wave · 试听";
        }
    }
    internal string Title => Current.Title;
    internal string Artist => Current.Artist;
    internal BitmapSource? Cover => Current.Cover;
    internal PlaybackStatus Status => Current.Status;
    internal bool Busy => Status.Busy;
    internal bool Playing => Status.Playing;
    internal double Seconds => Current.Seconds;
    internal double Duration => Current.Duration;
    internal float[]? Bands => Linked ? null : local.Output.Bands;
    internal int BufferedBytes => local.BufferedBytes;
    internal (int Opens, int Stalls) DeviceUsage => (local.Output.DeviceOpens, local.Output.Stalls);
    internal LocalArtwork? LocalCovers => local.LocalCovers;
    internal float Volume => local.Output.Volume;
    internal bool Muted => local.Output.Muted;
    internal void SetMuted(bool muted) { local.Output.SetMuted(muted); local.ApplyQQLevel(); }
    internal void SetVolume(double amount) { local.Output.SetVolume(amount); local.ApplyQQLevel(); }
    internal Task Toggle()
    {
        CommandVersion++;
        if (!Linked && (WaitingForRights || local.NeedsAccess && !Access.SignedIn) && RequestAccess != null)
            return RequestAccess();
        return Current.Toggle();
    }
    internal Task Seek(double fraction) { CommandVersion++; return Current.Seek(fraction); }
    internal Task Skip(int direction) { CommandVersion++; return Current.Skip(direction); }
    internal Task SkipFromDevice(int direction)
    {
        if (Linked) return Task.CompletedTask;
        CommandVersion++;
        return local.Skip(direction, interactive: false);
    }

    internal List<string> Files { get => local.Files; set => local.Files = value; }
    internal int Index { get => local.Index; set => local.Index = value; }
    internal bool Repeat { get => local.Repeat; set => local.Repeat = value; }
    internal bool Shuffle { get => local.Shuffle; set => local.Shuffle = value; }
    internal AccountAccess Access => local.Access;
    internal bool CanPlay(Song song) => Access.Allowed(song);
    internal IReadOnlyList<Song>? CloudQueue => local.Queue?.Items;
    internal int CloudIndex => local.Queue?.Index ?? 0;
    internal Song? CurrentCloud => local.Queue?.Current;
    internal void ReconcileQueue() => local.ReconcileQueue();

    internal Task Open(int index, bool start, double resume = 0)
    {
        CommandVersion++;
        Independent(false);
        return local.Open(index, start, resume);
    }
    internal bool Cue(MusicLibrary library, string? saved)
    {
        if (!local.Cue(library, saved)) return false;
        Independent();
        return true;
    }
    internal Task PlayList(IReadOnlyList<Song> songs, int index, string? listKey = null, double resume = 0)
    {
        CommandVersion++;
        if (!CanPlay(songs[index])) { Feedback?.Invoke("网易云暂未提供这首歌的公开播放权限"); return Task.CompletedTask; }
        Independent(false);
        return local.PlayList(songs, index, listKey, resume);
    }

    internal bool Linked { get; private set; }
    internal Session? Remote => external.Remote;
    internal bool Disconnected => external.Disconnected;
    internal string? SourceId => external.SourceId;
    internal Task<Session[]> Sessions() => external.Sessions();
    internal Task Refresh() => external.Refresh();
    internal void Independent(bool notify = true)
    {
        if (!Linked) return;
        if (PauseOnReturn) _ = external.PauseMusic();
        external.Reset();
        Linked = false;
        if (notify) Changed?.Invoke();
    }
    void Park()
    {
        if (Linked) return;
        CommandVersion++;
        local.Park();
        Linked = true;
    }
    internal void WaitFor(string label, string detail)
    {
        Park();
        external.WaitFor(label, detail);
    }
    internal void Link(Session session)
    {
        Park();
        external.Link(session);
    }
    public void Dispose()
    {
        Changed = null;
        Feedback = null;
        RequestAccess = null;
        external.Reset();
        local.Dispose();
    }
}
