using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SonnyWave;
using State = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal static class ClientChecks
{
    // Explicit opt-in only. None of these checks runs in verify.ps1. Only the
    // two supported clients are eligible. Never print media titles or account data.
    internal static async Task Inspect(Widget w)
    {
        var all = await w.P.Sessions();
        int unknown = 0;
        foreach (var session in all)
        {
            var kind = MediaSourceInfo.Identify(session.SourceAppUserModelId);
            if (kind == MusicApp.Other) { unknown++; continue; }
            var info = session.GetPlaybackInfo();
            var meta = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
            int audio = 0;
            await Task.Run(() => AppMixer.SessionLevel(pid =>
            {
                using var process = Process.GetProcessById(pid);
                if (AppMixer.Owner(process.ProcessName) == kind) audio++;
                return false;
            }, null, default));
            var timeline = session.GetTimelineProperties();
            Console.WriteLine($"{kind}: {info.PlaybackStatus}, title={meta.Title.Length > 0}, art={meta.Thumbnail != null}, play={info.Controls.IsPlayEnabled}, pause={info.Controls.IsPauseEnabled}, timeline={timeline.EndTime > timeline.StartTime}, audio sessions={audio}");
        }
        Console.WriteLine($"sessions={all.Length} ignored={unknown}");
    }

    // Read-only scans on one channel. No transport or volume commands, no desktop.
    internal static async Task Dual(Widget w)
    {
        w.S.AutoConnect = true; w.S.LockPlayer = true;
        w.P.PauseOnReturn = false;
        w.P.SetMuted(true);
        await w.P.Open(0, false, 13);
        bool playing = false;
        foreach (var target in new[] { MusicApp.NetEase, MusicApp.QQ, MusicApp.NetEase })
        {
            w.ConnectTo(target);
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(130);
                if (w.P.Remote != null && w.Connected == target && !w.P.Disconnected && w.P.Cover != null) break;
            }
            for (int i = 0; i < 2; i++)
            {
                await w.Scan(); await w.P.Refresh(); await w.UpdateMixer();
                if (!w.P.Linked || w.Connected != target || w.P.Remote == null || w.P.Disconnected)
                    throw new InvalidOperationException("lock did not hold for " + target);
                await Task.Delay(300);
            }
            if (w.P.Title.Length == 0 || w.P.Title == "正在联动") throw new InvalidOperationException("missing title");
            playing |= w.P.Playing;
            Console.WriteLine($"OK locked {target}: title available, cover={w.P.Cover != null}, playing={w.P.Playing}, timeline={w.P.Duration > 0}, mixer={w.CurrentLevel != null}");
        }
        w.SelectMode(false);
        if (w.P.Playing || w.P.Linked || Math.Abs(w.P.Seconds - 13) > .1) throw new InvalidOperationException("local position lost");
        Console.WriteLine($"OK three changes of selected source, local still paused at 13s, live playback observed={playing}, no client control");
    }

    // Observe a user-authorized client restart without starting any media.
    internal static async Task Reconnect(Widget w, MusicApp target)
    {
        var clock = Stopwatch.StartNew();
        w.S.AutoConnect = true; w.S.LockPlayer = true; w.S.PreferredPlayer = target;
        w.SelectMode(true);
        int stage = 0;
        while (clock.Elapsed < TimeSpan.FromMinutes(2))
        {
            await w.Scan();
            if (w.P.Remote != null && w.Connected != target) throw new InvalidOperationException("unexpected source");
            if (stage == 1 && w.P.Remote == null)
            {
                Console.WriteLine($"OK {target} waiting after client exit, t={clock.Elapsed.TotalSeconds:F1}");
                stage++;
            }
            else if (stage != 1 && w.P.Remote != null && !w.P.Disconnected)
            {
                await w.P.Refresh();
                if (w.P.Title != "正在联动" && !w.P.Disconnected)
                {
                    Console.WriteLine($"OK {target} {(stage == 0 ? "initial attach" : "reconnected")}, t={clock.Elapsed.TotalSeconds:F1}");
                    if (stage == 2) { w.SelectMode(false); return; }
                    stage++;
                }
            }
            await Task.Delay(500);
        }
        throw new TimeoutException("last completed stage " + stage);
    }

    internal static async Task Verify(Widget w, MusicApp target, bool exercise)
    {
        w.P.SetMuted(true);
        await w.P.Open(0, false, 13);
        w.S.AutoConnect = true;
        w.S.LockPlayer = true;
        w.S.PreferredPlayer = target;
        w.SelectMode(true);
        var clock = Stopwatch.StartNew();
        bool startedWaiting = w.P.Remote == null;
        Console.WriteLine($"{target}: locked auto-connect, initially waiting={startedWaiting}, control={exercise}");
        while (clock.Elapsed < TimeSpan.FromSeconds(exercise ? 45 : 10))
        {
            await w.Scan();
            if (w.P.Remote != null && w.Connected == target)
            {
                await w.P.Refresh();
                if (!w.P.Disconnected && w.P.Title != "正在联动") break;
            }
            await Task.Delay(280);
        }
        var session = w.P.Remote;
        if (session == null || w.Connected != target || w.P.Disconnected || !w.P.Linked)
            throw new InvalidOperationException("no supported media session for " + target);
        Console.WriteLine($"OK attached {target}, after={clock.Elapsed.TotalSeconds:F1}s, playing={w.P.Playing}, timeline={w.P.Duration > 0}");
        bool reached = w.P.Playing;
        try
        {
            if (exercise && !reached)
            {
                var controls = session.GetPlaybackInfo().Controls;
                if (!controls.IsPlayEnabled && !controls.IsPlayPauseToggleEnabled)
                    throw new InvalidOperationException("session has no play control");
                await w.P.Toggle();
            }
            for (int i = 0; i < (exercise ? 16 : 4); i++)
            {
                await Task.Delay(220);
                await w.P.Refresh();
                if (w.P.Playing) reached = true;
                if (w.P.Cover != null && (!exercise || reached)) break;
            }
            void Sample()
            {
                var t = session.GetTimelineProperties();
                Console.WriteLine($"sample {clock.Elapsed.TotalSeconds:F2}s playing={w.P.Playing} display={w.P.Seconds:F2} source={t.Position.TotalSeconds:F2} age={(DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds:F2}");
            }
            double time = w.P.Seconds;
            if (exercise)
            {
                Sample();
                for (int i = 0; i < 4; i++)
                {
                    await Task.Delay(440);
                    await w.P.Refresh();
                    Sample();
                }
            }
            await w.Scan();
            await w.P.Refresh();
            await w.UpdateMixer();
            if (w.Connected != target || w.P.Disconnected) throw new InvalidOperationException("lock lost during refresh");
            Console.WriteLine($"OK locked={target}, active={reached}, title={w.P.Title.Length > 0 && w.P.Title != "当前媒体"}, art={w.P.Cover != null}, advances={w.P.Seconds > time + .1}, app mixer found={w.CurrentLevel != null}");
            if (exercise && !reached) throw new InvalidOperationException("remote playback unavailable");
        }
        finally
        {
            if (exercise)
            {
                w.P.PauseOnReturn = true;
                w.SelectMode(false);
                await Task.Delay(700);
                if (session.GetPlaybackInfo().PlaybackStatus == State.Playing)
                {
                    await session.TryPauseAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                    throw new InvalidOperationException("client did not pause on return");
                }
                Console.WriteLine("OK pause on return confirmed by target session");
            }
            else w.SelectMode(false);
        }
        if (w.P.Playing || w.P.Linked || Math.Abs(w.P.Seconds - 13) > .1) throw new InvalidOperationException("local position lost");
        Console.WriteLine("OK independent channel still paused at 13 seconds");
    }
}
