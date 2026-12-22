using System.Threading;

namespace SonnyWave;

// The QQ web player owns login, playback and entitlement checks. No media URL,
// cookies or account credentials cross this boundary.
internal enum QQStart { Playing, NeedsLogin, Cancelled, Restricted, Unavailable }
internal readonly record struct QQFailure(string Message, double Elapsed, bool Interrupted);
internal interface IQQPlayback : IDisposable
{
    bool Loaded { get; }
    bool Playing { get; }
    double Seconds { get; }
    double Duration { get; }
    Action? StateChanged { get; set; }
    Action? Ended { get; set; }
    Action<QQFailure>? Failed { get; set; }
    Task<QQStart> Start(string mid, double seconds, bool interactive, CancellationToken cancellation);
    void Stop();
    Task Toggle();
    Task Seek(double fraction);
    void Level(float volume, bool muted);
}

internal sealed partial class IndependentPlayback
{
    IQQPlayback? qq;
    internal bool UsingQQ { get; private set; }
    internal void UseQQ(IQQPlayback player)
    {
        if (qq != null) throw new InvalidOperationException();
        qq = player;
        player.StateChanged = () => { if (UsingQQ && !loading && !disposed) Changed?.Invoke(); };
        player.Failed = failure =>
        {
            if (!UsingQQ || disposed || loading) return;
            resumeAt = double.IsFinite(failure.Elapsed) && failure.Elapsed > 0 ? failure.Elapsed : 0;
            if (failure.Interrupted && Queue != null)
                ScheduleRecovery(Queue.Current);
            Fail("QQ 音乐", failure.Message);
            Changed?.Invoke();
        };
        player.Ended = () =>
        {
            if (!UsingQQ || disposed || loading || Queue == null) return;
            var next = Repeat ? Queue.Index : Queue.Following(1, Shuffle);
            _ = Play(Queue, next, 1, interactive: false);
        };
        ApplyQQLevel();
    }
    internal void ApplyQQLevel() => qq?.Level(Output.Volume, Output.Muted);
    internal void PauseForQQLogout()
    {
        if (Queue?.Current.QQ == true) CancelRecovery();
        if (!UsingQQ) return;
        resumeAt = Seconds;
        Reset(keepQueue: true);
        Artist = Queue?.Current.Artist ?? "QQ 音乐";
        Changed?.Invoke();
    }

    void StopQQ()
    {
        if (!UsingQQ) return;
        UsingQQ = false;
        qq?.Stop();
    }

    // A cancelled or superseded request can never start a late track. Only an
    // explicit selection can present a website sign-in window.
    async Task<QQStart> OpenQQ(Song song, double position, bool interactive, CancellationToken ct)
    {
        if (qq == null) return QQStart.Unavailable;
        UsingQQ = true;
        Artist = "正在连接 QQ 音乐…";
        Changed?.Invoke();
        // The sign-in dialog needs its own deadline, longer than an audio download.
        job?.CancelAfter(Timeout.InfiniteTimeSpan);
        return await qq.Start(song.Id, position, interactive, ct);
    }
}
