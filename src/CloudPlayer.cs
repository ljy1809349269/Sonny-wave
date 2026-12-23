using System.Threading;

namespace SonnyWave;

// Owns local, preview and playlist playback. Every asynchronous open owns a generation.
// A superseded result is disposed without changing the active stream or UI.
internal sealed partial class IndependentPlayback : ITransport, IDisposable
{
    internal readonly AudioOutput Output;
    readonly ITrackProvider provider;
    internal LocalArtwork? LocalCovers => (provider as TrackProvider)?.LocalCovers;
    internal IndependentPlayback(AudioOutput output, ITrackProvider provider)
    {
        Output = output;
        this.provider = provider;
        output.Ended = OnEnded;
    }

    public string Title { get; private set; } = "Sea Glass";
    public string Artist { get; private set; } = "Sonny wave";
    public BitmapSource? Cover { get; private set; }
    public PlaybackStatus Status => new(PlaybackMode.Independent,
        loading ? TransportState.Loading : failed ? TransportState.Failed :
        UsingQQ && qq?.Playing == true || Output.Playing ? TransportState.Playing :
        UsingQQ && qq?.Loaded == true || Output.Loaded ? TransportState.Paused :
        Queue != null || Files.Count > 0 ? TransportState.Ready : TransportState.Idle);
    public double Duration => UsingQQ ? qq!.Duration : Output.Loaded ? Output.Duration : WaitingForRights ? 0 : Files.Count == 0 && Queue == null ? 48 : 0;
    public double Seconds => UsingQQ ? qq!.Seconds : Output.Loaded ? Output.Seconds : resumeAt;
    internal Action? Changed;
    internal Action<string>? Feedback;
    internal List<string> Files = [];
    internal int Index;
    internal bool Repeat, Shuffle;
    internal SongQueue? Queue { get; private set; }
    internal readonly AccountAccess Access = new();
    internal int BufferedBytes { get; private set; }
    int revision;
    string? preparedId;
    internal void ClearPreparation()
    {
        preparedId = null;
        if (provider is TrackProvider tracks) tracks.Forget();
    }
    internal void PrepareNext()
    {
        if (!Output.Playing || Shuffle || Repeat || Queue == null || Queue.Items.Count < 2 ||
            provider is not TrackProvider tracks || Duration - Seconds is < 2 or > 21) return;
        var next = Queue.Items[(Queue.Index + 1) % Queue.Items.Count];
        if (next.Id == preparedId || !Access.Allowed(next)) return;
        preparedId = next.Id;
        _ = tracks.Prepare(next, Access.Session);
    }
    bool loading, failed, disposed;
    internal bool NeedsAccess { get; private set; }
    // A short-lived playback intent belongs to just one track, one queue and
    // one account. It cannot survive a new command, mode change or restart.
    sealed record PendingRetry(int Version, Song Track, MusicAccount? Owner, string? Profile, long Until);
    PendingRetry? retry;
    int recoveryVersion;
    internal void CancelRecovery() { retry = null; outputDeadline = 0; ++recoveryVersion; }
    void ScheduleRecovery(Song current) => retry =
        new(revision, current, Access.Session, Access.Session?.ProfileKey, Environment.TickCount64 + 60000);
    internal Task Reconnect(long now)
    {
        var pending = retry;
        retry = null;
        if (pending == null || disposed || !failed || loading || revision != pending.Version ||
            now >= pending.Until || Queue == null || Queue.Current != pending.Track ||
            pending.Owner != Access.Session || pending.Profile != Access.Session?.ProfileKey ||
            !Access.Allowed(Queue.Current)) return Task.CompletedTask;
        return Play(Queue, Queue.Index, 1, interactive: false, reconnecting: true);
    }
    CancellationTokenSource? job;

    void Reset(bool keepQueue = false)
    {
        ++revision;
        CancelRecovery();
        NeedsAccess = false;
        StopQQ();
        if (!keepQueue) resumeAt = 0;
        preparedId = null;
        job?.Cancel();
        job?.Dispose();
        job = null;
        Output.Reset();
        loading = failed = false;
        BufferedBytes = 0;
        if (!keepQueue) { Queue = null; Deferred = null; }
    }

    internal void Park()
    {
        CancelRecovery();
        ClearPreparation();
        if (UsingQQ && !loading)
        {
            resumeAt = Seconds;
            StopQQ();
        }
        if (Output.Playing) Output.Pause();
        if (!loading) return;
        Reset(keepQueue: true);
        if (Queue != null) { Title = Queue.Current.Title; Artist = Queue.Current.Artist; }
    }

    internal void ReconcileQueue()
    {
        if (Deferred is { } waiting && (Access.Allowed(waiting.Songs[waiting.Index]) ||
                Queue == null && waiting.Songs.Any(Access.Allowed)))
        {
            RestoreQueue(waiting.Songs, waiting.Index, waiting.Seconds);
            return;
        }
        if (Queue == null) return;
        if (Queue.Reconcile(Access.Allowed)) return;
        // If a grant is revoked, release the decoder immediately and stay paused.
        // Keep all occurrences, including tracks absent from the library now.
        var restore = Deferred ?? new DeferredSelection(Queue.Original, Queue.SourceIndex, Seconds);
        RestoreQueue(restore.Songs, restore.Index, restore.Seconds);
    }

    internal bool Cue(MusicLibrary library, string? saved)
    {
        bool Eligible(Song song) => song.Cloud && Access.Allowed(song);
        var lists = library.Lists.Where(x => x.Service == MusicServices.Net);
        // Legacy settings stored only the song id. Keep the intent even if a
        // membership check hasn't finished yet.
        var target = saved == null ? null : lists.FirstOrDefault(x => x.Songs.Any(t => t.Cloud && t.Id == saved));
        target ??= lists.FirstOrDefault(x => x.Songs.Any(Eligible));
        if (target == null || disposed) return false;
        int index = target.Songs.FindIndex(x => x.Cloud && x.Id == saved);
        if (index < 0) index = target.Songs.FindIndex(Eligible);
        return RestoreQueue(target.Songs, index, 0);
    }

    internal async Task Open(int index, bool start, double resume = 0)
    {
        if (disposed) return;
        ClearPreparation();
        Reset();
        resumeAt = double.IsFinite(resume) ? Max(0, resume) : 0;
        Index = Files.Count == 0 ? 0 : Clamp(index, 0, Files.Count - 1);
        var file = Files.Count == 0 ? null : Files[Index];
        int token = revision;
        job = new();
        var ct = job.Token;
        loading = true;
        Changed?.Invoke();
        try
        {
            var data = await provider.OpenFile(file, ct);
            if (token != revision) { data.Audio.Dispose(); return; }
            Output.Load(data.Audio, resumeAt);
            resumeAt = 0;
            Title = data.Title; Artist = data.Artist; Cover = data.Art;
            if (start) Output.Start();
            if (data.LocalCover != null) _ = SetLocalCover(data.LocalCover, token, ct);
        }
        catch (Exception ex)
        {
            if (token != revision) return;
            Title = file == null ? "Sea Glass" : Path.GetFileNameWithoutExtension(file); Cover = null;
            Fail("无法播放", NetworkRecovery.Describe(ex));
        }
        finally { if (token == revision) { loading = false; Changed?.Invoke(); } }
    }

    void Fail(string label, string reason)
    {
        if (Output.Loaded) resumeAt = Output.Seconds;
        StopQQ();
        Output.Reset();
        BufferedBytes = 0;
        failed = true;
        Artist = label;
        Feedback?.Invoke(reason);
    }

    internal Task PlayList(IReadOnlyList<Song> source, int index, string? listKey = null, double resume = 0)
    {
        var queue = new SongQueue(source, index, Access.Allowed) { ListKey = listKey };
        return Play(queue, queue.Index, 1, initial: resume);
    }

    async Task Play(SongQueue queue, int index, int direction, bool interactive = true, double initial = 0, bool reconnecting = false)
    {
        if (disposed) return;
        var previous = Queue?.Current;
        var resume = Queue == queue && queue.Index == index ? resumeAt : Max(initial, 0);
        var artwork = Cover;
        Reset();
        int token = revision;
        int recovery = recoveryVersion;
        Queue = queue;
        resumeAt = double.IsFinite(resume) ? resume : 0;
        queue.Select(index);
        job = new(TimeSpan.FromSeconds(40));
        var ct = job.Token;
        loading = true;
        try
        {
            // A click must play the requested track or give a reason. A natural
            // transition can bypass a bounded number of unavailable tracks.
            int attempts = interactive || reconnecting || Repeat ? 1 : Min(8, queue.Items.Count);
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt != 0)
                {
                    queue.Select(SongQueue.Next(queue.Index, queue.Items.Count, direction, false));
                    resumeAt = 0;
                }
                var song = queue.Current;
                Title = song.Title; Artist = song.File == null && !NetworkRecovery.Online ? "等待网络恢复…" : "正在缓冲…"; Cover = previous?.Same(song) == true ? artwork : null;
                Changed?.Invoke();
                if (Cover == null) _ = SetArt(song, token, ct);
                // Prefer an exact local match. QQ otherwise plays through its own
                // page, never through the NetEase transport or a browser jump.
                var account = Access.Session;
                string? profile = account?.ProfileKey;
                var data = song.QQ && song.File == null ? null : await provider.OpenSong(song, account, ct);
                if (data == null && song.QQ)
                {
                    if (token != revision) return;
                    ct.ThrowIfCancellationRequested();
                    bool prompt = interactive && attempt == 0;
                    var result = await OpenQQ(song, resumeAt, prompt, ct);
                    if (token != revision) return;
                    ct.ThrowIfCancellationRequested();
                    if (result == QQStart.Playing)
                    {
                        resumeAt = 0;
                        Artist = song.Artist.Length == 0 ? "QQ 音乐" : song.Artist;
                        if (attempt > 0) Feedback?.Invoke("已跳过暂不可播的曲目");
                        return;
                    }
                    StopQQ();
                    job?.CancelAfter(TimeSpan.FromSeconds(40));
                    if (result == QQStart.Cancelled)
                    {
                        Artist = song.Artist;
                        Feedback?.Invoke("已取消登录，点击播放可继续");
                        return;
                    }
                    if (result == QQStart.Restricted && attempt + 1 < attempts) continue;
                    Fail("QQ 音乐", result switch
                    {
                        QQStart.NeedsLogin => "请点播放，登录 QQ 音乐后继续",
                        QQStart.Restricted => "QQ 音乐暂未提供这首歌的完整播放权限",
                        _ => "QQ 音乐暂时无法播放，请点击重试"
                    });
                    return;
                }
                if (token != revision || ct.IsCancellationRequested)
                {
                    data?.Audio.Dispose();
                    if (token != revision) return;
                    ct.ThrowIfCancellationRequested();
                }
                if (song.Cloud && account != null && (account != Access.Session || profile != account.ProfileKey || !account.Verified))
                {
                    data?.Audio.Dispose();
                    Fail("账号已更改", "播放账号已变化，请重新点播放");
                    return;
                }
                if (data == null)
                {
                    if (attempt + 1 < attempts) continue;
                    NeedsAccess = song.Cloud && !Access.SignedIn;
                    Fail(NeedsAccess ? "网易云 · 等待登录" : "暂不可播", NeedsAccess
                        ? "未取得完整音频 · 再点播放登录网易云"
                        : "当前账号暂未获得完整播放权限");
                    return;
                }
                Output.Load(data.Audio, resumeAt);
                resumeAt = 0;
                BufferedBytes = data.BufferedBytes;
                Cover = data.Art ?? Cover;
                Artist = song.Artist.Length > 0 ? song.Artist : data.Artist;
                Output.Start();
                if (data.LocalCover != null) _ = SetLocalCover(data.LocalCover, token, ct);
                if (attempt != 0) Feedback?.Invoke("已跳过暂不可播的曲目");
                return;
            }
            Fail("暂不可播", "未取得播放权限，请换一首");
        }
        catch (Exception ex)
        {
            if (token != revision) return;
            var selected = queue.Current;
            if (recovery == recoveryVersion && !reconnecting && (selected.Cloud || selected.QQ) && NetworkRecovery.CanResume(ex))
            {
                ScheduleRecovery(selected);
                Fail("网络连接中断", "一分钟内重新联网将重试 · 也可点播放重试");
            }
            else Fail("加载失败", NetworkRecovery.Describe(ex));
        }
        finally { if (token == revision) { loading = false; Changed?.Invoke(); } }
    }

    // Playback and natural track changes must never wait for a picture. In particular,
    // ignore late results from a cancelled open, even if a decoder ignores the token.
    async Task SetLocalCover(Func<CancellationToken, Task<BitmapSource?>> load, int token, CancellationToken ct)
    {
        BitmapSource? image;
        try { image = await load(ct).WaitAsync(TimeSpan.FromSeconds(5), ct); }
        catch (Exception) { return; }
        if (disposed || token != revision || ct.IsCancellationRequested || image == null || !Output.Loaded) return;
        Cover = image;
        Changed?.Invoke();
    }

    async Task SetArt(Song song, int token, CancellationToken ct)
    {
        try
        {
            var image = await provider.Picture(song, ct);
            if (token == revision && !ct.IsCancellationRequested && Queue?.Current == song && Cover == null && image != null)
            {
                Cover = image; Changed?.Invoke();
            }
        }
        catch (Exception) { /* Cover art is optional. */ }
    }

    public async Task Toggle()
    {
        if (disposed) return;
        CancelRecovery();
        if (WaitingForRights) { Feedback?.Invoke("请登录网易云或刷新歌曲权限"); return; }
        if (loading)
        {
            // Both a direct file open and the built-in sample are cancellable,
            // even when playback has no SongQueue. Invalidate late decoder callbacks.
            Reset(keepQueue: true);
            if (Queue == null)
            {
                Title = (uint)Index < Files.Count ? Path.GetFileNameWithoutExtension(Files[Index]) : "Sea Glass";
                Cover = null;
            }
            Artist = "缓冲已取消 · 点击重试";
            Changed?.Invoke();
            return;
        }
        if (UsingQQ && qq?.Loaded == true) { await qq.Toggle(); return; }
        if (!Output.Loaded)
        {
            if (Queue != null) await Play(Queue, Queue.Index, 1);
            else await Open(Index, true, resumeAt);
            return;
        }
        try { if (Output.Playing) Output.Pause(); else Output.Start(); }
        catch { Fail("无法播放", "音频输出中断"); }
        Changed?.Invoke();
    }

    public Task Skip(int direction) => Skip(direction, interactive: true);
    internal async Task Skip(int direction, bool interactive)
    {
        if (WaitingForRights) { Feedback?.Invoke("请登录网易云或刷新歌曲权限"); return; }
        if (Queue != null)
        {
            int next = Queue.Following(direction, Shuffle);
            await Play(Queue, next, direction, interactive);
            return;
        }
        if (Files.Count == 0) { Feedback?.Invoke("拖入歌曲或双击唱片打开音乐"); return; }
        await Open(SongQueue.Next(Index, Files.Count, direction, Shuffle), true);
    }

    public async Task Seek(double fraction)
    {
        if (Duration <= 0 || !double.IsFinite(fraction)) return;
        var target = Clamp(fraction, 0, .999) * Duration;
        if (UsingQQ) { await qq!.Seek(Clamp(fraction, 0, .999)); return; }
        if (!Output.Loaded) { await Open(Index, false, target); return; }
        try { Output.Seek(target); Changed?.Invoke(); }
        catch { Feedback?.Invoke("这首歌无法定位"); }
    }

    long lastDeviceRetry, outputDeadline;
    internal bool RecoverOutput(bool interrupted = false, long? at = null)
    {
        if (disposed) return true;
        if (!Output.Loaded) { outputDeadline = 0; Output.ClosePort(); return true; }
        if (loading) return true;
        long now = at ?? Environment.TickCount64;
        // A Bluetooth handoff may report no default device before a replacement.
        // Keep the initial deadline fixed. Repeated notifications cannot extend it.
        bool active = interrupted || Output.Playing;
        bool retrying = !active && outputDeadline > now;
        if (!retrying) outputDeadline = 0;
        try
        {
            Output.Rebind(active || retrying);
            outputDeadline = 0;
            Changed?.Invoke();
            return true;
        }
        catch
        {
            Output.Rebind(false);
            if (active) outputDeadline = now + 8000;
            if (!retrying) Feedback?.Invoke("音频输出中断 · 检查设备后点击播放");
            Changed?.Invoke();
            return false;
        }
    }

    void OnEnded(Exception? error)
    {
        if (disposed) return;
        if (error != null)
        {
            var now = Environment.TickCount64;
            if (lastDeviceRetry == 0 || now - lastDeviceRetry >= 5000)
            {
                lastDeviceRetry = now;
                RecoverOutput(interrupted: true);
            }
            else
            {
                outputDeadline = 0;
                Output.Rebind(false);
                Feedback?.Invoke("音频设备暂不可用 · 点击播放重试");
                Changed?.Invoke();
            }
            return;
        }
        if (!Repeat && Queue != null) { _ = Play(Queue, Queue.Following(1, Shuffle), 1, interactive: false); return; }
        if (!Repeat && Files.Count > 1) { _ = Skip(1); return; }
        try { Output.Seek(0); if (Repeat) Output.Start(); }
        catch { Fail("无法播放", "播放失败"); }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        ClearPreparation();
        disposed = true;
        LocalCovers?.Clear();
        Output.Ended = null;
        Reset();
        qq?.Dispose();
        Output.Dispose();
    }
}
