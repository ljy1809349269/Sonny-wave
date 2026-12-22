using System.Diagnostics;
using System.Threading;

namespace SonnyWave;

// Owns a single QQ Music session across tracks. All calls run on the WPF dispatcher.
// A track may unmute only after the official player shows its MID and playback
// advances. A new selection invalidates every pending command and observer.
internal sealed class QQWebPlayback(IQQSite site) : IQQPlayback
{
    internal Action? AccountChanged;
    public Action? StateChanged { get; set; }
    public Action? Ended { get; set; }
    public Action<QQFailure>? Failed { get; set; }
    public bool Loaded { get; private set; }
    public bool Playing { get; private set; }
    public double Duration { get; private set; }
    public double Seconds => Clamp(position + (Playing ? clock.Elapsed.TotalSeconds : 0), 0, Duration);
    internal bool SignedIn { get; private set; }
    internal bool SigningIn { get; private set; }
    readonly Stopwatch clock = new();
    double position;
    float volume;
    bool muted = true, disposed;
    int generation, commands;
    string media = "";
    CancellationTokenSource? active;
    bool Current(int version) => !disposed && generation == version;

    void Identity(bool granted)
    {
        if (SignedIn == granted) return;
        SignedIn = granted;
        AccountChanged?.Invoke();
    }

    async Task<bool> Authorize(int version, CancellationToken ct)
    {
        SigningIn = true;
        AccountChanged?.Invoke();
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromMinutes(6));
            if (!await site.Login(wait.Token) || !Current(version)) return false;
            Identity(true);
            return true;
        }
        finally
        {
            if (Current(version)) { SigningIn = false; AccountChanged?.Invoke(); }
        }
    }

    internal async Task<bool> SignIn()
    {
        if (disposed || SigningIn || Loaded) return SignedIn;
        Stop();
        int version = generation;
        active = new();
        try { return await Authorize(version, active.Token); }
        finally { if (Current(version)) Stop(); }
    }

    internal async Task SignOut()
    {
        Stop();
        Identity(false);
        await site.Logout();
    }

    public void Stop()
    {
        ++generation;
        ++commands;
        site.Muted = true;
        var previous = active;
        active = null;
        previous?.Cancel(); previous?.Dispose();
        if (previous != null) site.Reset();
        Loaded = Playing = false;
        Duration = position = 0; media = "";
        clock.Reset();
        if (SigningIn) { SigningIn = false; AccountChanged?.Invoke(); }
    }

    public async Task<QQStart> Start(string mid, double seconds, bool interactive, CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellation.ThrowIfCancellationRequested();
        if (!MusicServices.QQMid(mid)) return QQStart.Unavailable;
        Stop();
        int version = generation;
        media = mid;
        active = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var ct = active.Token;
        try
        {
            for (int pass = 0; pass < 2; pass++)
            {
                ct.ThrowIfCancellationRequested();
                var result = await Select(mid, seconds, version, ct);
                if (!Current(version)) return QQStart.Cancelled;
                if (result != QQStart.NeedsLogin || !interactive || pass != 0) return result;
                if (!await Authorize(version, ct)) return QQStart.Cancelled;
            }
            return QQStart.NeedsLogin;
        }
        catch (OperationCanceledException) when (!Current(version)) { return QQStart.Cancelled; }
        finally { if (Current(version) && !Loaded) Stop(); }
    }

    async Task<QQStart> Select(string mid, double resume, int version, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(TimeSpan.FromSeconds(40));
        var token = wait.Token;
        await site.Navigate(QQControls.Detail(mid), token);
        var elapsed = Stopwatch.StartNew();
        int attempts = 0;
        long last = -5000;
        bool requested = false;
        double previous = -1;
        while (elapsed.Elapsed < TimeSpan.FromSeconds(19))
        {
            await Task.Delay(200, token);
            var page = await site.Read();
            token.ThrowIfCancellationRequested();
            if (!Current(version)) return QQStart.Cancelled;
            if (page.Signed) Identity(true);
            if (page.Login || page.Guest && (page.Trial || page.Blocked))
            {
                Identity(false);
                return QQStart.NeedsLogin;
            }
            if (page.Detail)
            {
                if (elapsed.ElapsedMilliseconds < 550 || elapsed.ElapsedMilliseconds - last < 2400 || attempts >= 2) continue;
                last = elapsed.ElapsedMilliseconds;
                attempts++;
                await site.Read("select");
                continue;
            }
            if (!page.Player || page.Mid != mid) continue;
            if (page.Trial || page.Blocked) return QQStart.Restricted;
            if (page.Guest && !page.Playing && requested && elapsed.ElapsedMilliseconds - last > 3000)
            {
                Identity(false);
                return QQStart.NeedsLogin;
            }
            if (!page.Playing && !requested && elapsed.ElapsedMilliseconds - last > 650)
            {
                requested = true;
                await site.Read("play");
                continue;
            }
            if (page.Duration <= 0 || !page.Playing && page.Seconds <= 0) continue;
            // A label or a duration alone can also describe a paused preview.
            if (previous < 0) { previous = page.Seconds; continue; }
            if (page.Seconds <= previous) continue;
            Duration = page.Duration;
            var start = page.Seconds;
            // Return to the requested position after the muted readiness check.
            if (Duration > 2)
            {
                double target = resume > 0 && resume < Duration - 1 ? resume : 0;
                var seek = await site.Read("seek", target / Duration);
                if (seek.Done) start = target;
            }
            token.ThrowIfCancellationRequested();
            if (!Current(version)) return QQStart.Cancelled;
            Loaded = true;
            Update(true, start);
            await SyncLevel(version, commands);
            if (!Current(version)) return QQStart.Cancelled;
            _ = Observe(version, ct);
            return QQStart.Playing;
        }
        return QQStart.Unavailable;
    }

    void Update(bool playing, double next)
    {
        position = next;
        clock.Reset();
        if (playing) clock.Start();
        Playing = playing;
    }

    void FailAtPosition(string message, bool disconnected = false)
    {
        // Freeze the position before disposing the website, even if its next
        // observation belongs to a different track. A paused site stays paused.
        var failure = new QQFailure(message, Seconds, disconnected && Playing);
        Stop();
        Failed?.Invoke(failure);
    }

    async Task Observe(int version, CancellationToken ct)
    {
        int missing = 0;
        long idle = Environment.TickCount64;
        double last = -1;
        try
        {
            while (Current(version))
            {
                await Task.Delay(Playing ? 400 : 1000, ct);
                int operation = commands;
                var state = await site.Read();
                if (!Current(version)) return;
                if (operation != commands) continue;
                bool nearEnd = Seconds >= Duration - 1.5 && Duration > 0;
                if (state.Player && (state.Mid != media && state.Mid.Length != 0 ||
                    nearEnd && Playing && (state.Seconds < 1.5 || !state.Playing)))
                {
                    if (nearEnd && Playing) { Stop(); Ended?.Invoke(); }
                    else FailAtPosition("QQ 音乐曲目已变化，请点播放重试");
                    return;
                }
                if (state.Trial || state.Blocked || state.Login)
                {
                    if (state.Login || state.Guest) Identity(false);
                    FailAtPosition(state.Login ? "登录 QQ 音乐后可继续" : "QQ 音乐未提供这首歌的完整播放权限");
                    return;
                }
                if (!state.Player || state.Mid != media || state.Duration <= 0)
                {
                    site.Muted = true;
                    if (++missing < 5) continue;
                    throw new IOException();
                }
                if (missing > 0) { missing = 0; ApplyMute(); }
                bool changed = Playing != state.Playing;
                if (changed || state.Seconds != last || !state.Playing)
                {
                    idle = Environment.TickCount64;
                    last = state.Seconds;
                }
                else if (Environment.TickCount64 - idle > 15000) throw new IOException();
                if (changed || Seconds < state.Seconds || Seconds - state.Seconds > 1.25)
                    Update(state.Playing, state.Seconds);
                if (changed) StateChanged?.Invoke();
            }
        }
        catch (Exception) when (!Current(version) || ct.IsCancellationRequested) { }
        catch
        {
            FailAtPosition("QQ 音乐连接中断，已保留进度 · 点播放重试", disconnected: true);
        }
    }

    void ApplyMute() => site.Muted = !Loaded || !Playing || muted || volume <= 0;

    public void Level(float amount, bool silent)
    {
        volume = float.IsFinite(amount) ? Clamp(amount, 0, 1) : 0;
        muted = silent;
        if (silent || volume == 0) site.Muted = true;
        if (Loaded) _ = SyncLevel(generation, ++commands);
    }

    async Task SyncLevel(int version, int operation)
    {
        try
        {
            if (!Current(version) || !Loaded) return;
            var state = await site.Read("volume", volume);
            if (!Current(version) || operation != commands) return;
            if (!state.Done && state.Volume < 0 || !state.Player || state.Mid != media || state.Trial || state.Blocked || state.Login) throw new IOException();
            ApplyMute();
        }
        catch { if (Current(version) && operation == commands) CommandError(); }
    }

    void CommandError()
    {
        FailAtPosition("QQ 音乐没有响应，请点播放重试");
    }

    public async Task Toggle()
    {
        if (!Loaded) return;
        int version = generation;
        int operation = ++commands;
        try
        {
            bool target = !Playing;
            if (!target) site.Muted = true;
            var state = await site.Read(target ? "play" : "pause");
            if (!Current(version) || operation != commands) return;
            if (!state.Player || state.Mid != media || state.Trial || state.Blocked || state.Login) { CommandError(); return; }
            if (!state.Done && state.Playing != target) { CommandError(); return; }
            Update(target, Seconds);
            ApplyMute();
            StateChanged?.Invoke();
        }
        catch { if (Current(version) && operation == commands) CommandError(); }
    }

    public async Task Seek(double fraction)
    {
        if (!Loaded || !double.IsFinite(fraction)) return;
        int version = generation;
        int operation = ++commands;
        try
        {
            var state = await site.Read("seek", fraction);
            if (!Current(version) || operation != commands) return;
            if (!state.Player || state.Mid != media || state.Trial || state.Blocked || state.Login) { CommandError(); return; }
            if (state.Done) Update(Playing, fraction * Duration);
            StateChanged?.Invoke();
        }
        catch { if (Current(version) && operation == commands) CommandError(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        site.Dispose();
    }
}
