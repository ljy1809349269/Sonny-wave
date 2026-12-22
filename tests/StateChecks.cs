using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using SonnyWave;

internal static class StateChecks
{
    static void Check(bool result, string label)
    {
        if (!result) throw new Exception(label);
        Console.WriteLine("OK " + label);
    }

    sealed class TestStream : WaveStream
    {
        public bool Released;
        public override WaveFormat WaveFormat { get; } = new(44100, 16, 1);
        public override long Length => 44100 * 2 * 30;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        protected override void Dispose(bool disposing) { Released = true; base.Dispose(disposing); }
    }

    // Ignores cancellation to exercise stale completion, including the decoder ownership handoff.
    sealed class LateSource : ITrackProvider
    {
        public CancellationToken Token;
        public TaskCompletionSource<LoadedTrack?> Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<BitmapSource?> Picture(Song song, CancellationToken ct) => Task.FromResult<BitmapSource?>(null);
        public TaskCompletionSource<LoadedTrack>? PendingFile;
        public CancellationToken FileToken;
        public Task<LoadedTrack> OpenFile(string? file, CancellationToken ct)
        {
            FileToken = ct;
            return PendingFile?.Task ?? Task.FromResult(new LoadedTrack(new TestStream(), "local", "musician", null));
        }
        public Task<LoadedTrack?> OpenSong(Song song, MusicAccount? account, CancellationToken ct)
        {
            Token = ct;
            return Pending.Task;
        }
    }

    internal static async Task Verify(Widget widget)
    {
        var track = new Song("duplicate", "test", "", "1", Cloud: true);
        var other = track with { Id = "2" };
        var queue = new SongQueue([track, other, track], 2, _ => true);
        Check(queue.Reconcile(s => s != other) && queue.Index == 1 && queue.Items.Count == 2, "preserve second occurrence after rights shrink");
        Check(queue.Reconcile(_ => true) && queue.Index == 2 && !queue.Reconcile(s => s != track), "restore and revoke while retaining source order");
        Check(SongQueue.Next(0, 4, -1, false) == 3 && SongQueue.Next(3, 4, 1, false) == 0, "sequential wrap");
        for (int i = 0; i < 1000; i++) if (SongQueue.Next(1, 3, 1, true) == 1) throw new Exception("shuffle repeated");
        var clock = new MediaTimeline();
        var now = DateTimeOffset.UtcNow;
        var pausedAt = now.AddSeconds(-35);
        clock.Update(false, 5.01, 200, pausedAt, now);
        clock.Update(true, 5.01, 200, pausedAt, now);
        clock.Update(true, 5.01, 200, pausedAt, now.AddSeconds(.7));
        Check(Math.Abs(clock.At(now.AddSeconds(.8)) - 5.81) < .001, "QQ resume ignores stale 35-second pause timestamp");
        clock.Update(true, 5.96, 200, now.AddSeconds(.95), now.AddSeconds(1.1));
        Check(Math.Abs(clock.At(now.AddSeconds(1.1)) - 6.11) < .001, "fresh timeline follows remote clock");
        clock.Update(false, 5.96, 200, now.AddSeconds(.95), now.AddSeconds(1.2));
        Check(Math.Abs(clock.At(now.AddMinutes(2)) - 6.21) < .001, "delayed pause sample holds still");
        clock.Update(false, 90, 200, now.AddSeconds(4), now.AddSeconds(4));
        Check(clock.At(now.AddSeconds(8)) == 90, "remote seek while paused");
        clock.Clear();
        clock.Update(true, 90, 200, now.AddSeconds(-25), now);
        Check(clock.At(now) == 115, "first attachment can interpolate an existing session");
        clock.Clear();
        Check(clock.At(now) == 0 && clock.Duration == 0 && !clock.Playing, "disconnect clears stale progress");
        var binding = new MixerBinding();
        Check(binding.Select([("a", false), ("b", false)], false) == -1, "ambiguous paused sessions cannot be guessed");
        Check(binding.Select([("a", false), ("b", true)], false) == 1 &&
            binding.Select([("b", false), ("a", false)], false) == 0 &&
            binding.Select([("a", false), ("b", false)], true) == 1,
            "retain a single previously active mixer session across pause and reordering");
        Check(binding.Select([("a", true), ("b", false)], true) == -1, "stale volume change cannot affect a new output");
        Check(binding.Select([("b", true), ("a", true)], false) == -1 &&
            binding.Select([("a", false), ("b", false)], false) == -1, "multiple active outputs clear ambiguous binding");
        Check(binding.Select([("a", true)], false) == 0 && binding.Select([], false) == -1 &&
            binding.Select([("a", false), ("b", false)], false) == -1, "disconnect releases mixer identity");
        var connection = new ConnectionPolicy();
        var a = new MediaSourceInfo("a", MusicApp.NetEase, true);
        var b = new MediaSourceInfo("b", MusicApp.QQ, true);
        Check(connection.Evaluate([b], a.App, true, true, "a", false, false).Action == LinkAction.Stay &&
            connection.Evaluate([b], a.App, true, true, "a", false, false).Action == LinkAction.Wait, "two misses before waiting");
        Check(connection.Evaluate([b, a], a.App, true, true, null, false, false).Choice == a, "locked reconnect");
        connection.Restart(true);
        Check(connection.Evaluate([a, b], a.App, true, false, "b", false, false).Action == LinkAction.Stay, "manual source keeps ownership");

        // A simulated wake must not attach a test widget to the real desktop.
        widget.S.Desktop = false; widget.S.AutoConnect = false;
        widget.P.SetMuted(true); widget.P.SetVolume(0);
        await widget.P.Open(0, true, 2);
        await Task.Delay(240);
        var at = widget.P.Seconds;
        widget.RecoverMedia(true);
        await Task.Delay(280);
        Check(widget.P.Playing && widget.P.Muted && widget.P.Seconds > at && widget.P.Seconds < at + 2, "muted active renderer resumes after device rebind");
        await widget.P.Toggle();
        widget.RecoverMedia(false);
        Check(!widget.P.Playing && widget.P.Seconds > 2, "paused output stays paused after rebind");
        var source = new LateSource();
        using var p = new Player(action => widget.Dispatcher.BeginInvoke(action), source);
        p.SetMuted(true); p.SetVolume(0);
        var first = p.PlayList([track], 0);
        Check(p.Status == new PlaybackStatus(PlaybackMode.Independent, TransportState.Loading), "loading status");
        p.WaitFor("external", "waiting");
        Check(p.Status.Mode == PlaybackMode.Waiting && source.Token.IsCancellationRequested, "switching mode cancels pending audio");
        var stale = new TestStream();
        source.Pending.SetResult(new LoadedTrack(stale, "late", "", null, 15));
        await first;
        Check(stale.Released && p.Title == "external" && p.BufferedBytes == 0, "late audio disposed while linked");
        p.Independent();
        Check(p.CurrentCloud == track && p.Title == track.Title && !p.Playing, "parked selection restored");
        source.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = p.Toggle();
        await p.Open(0, false, 4);
        stale = new TestStream();
        source.Pending.SetResult(new LoadedTrack(stale, "late", "", null, 15));
        await second;
        Check(stale.Released && p.Title == "local" && !p.Playing && p.CurrentCloud == null && Math.Abs(p.Seconds - 4) < .01, "late request cannot overwrite local resume");
        source.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = p.PlayList([other], 0);
        await p.Toggle();
        source.Pending.SetResult(null);
        await third;
        Check(!p.Busy && !p.Playing && p.CurrentCloud == other && source.Token.IsCancellationRequested, "cancel buffering without losing retry");
        p.WaitFor("external", "waiting");
        p.Independent();
        p.WaitFor("external", "waiting");
        Check(p.Status.Mode == PlaybackMode.Waiting && p.Title == "external", "repeated wait transition");
        p.Independent();
        foreach (bool file in new[] { true, false })
        {
            p.Files = file ? ["first.wav", "second.wav"] : [];
            source.PendingFile = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = p.Open(1, true);
            await p.Toggle();
            Check(source.FileToken.IsCancellationRequested && !p.Busy && !p.Playing &&
                p.Title == (file ? "second" : "Sea Glass"), "cancel loading from " + (file ? "local track" : "preview"));
            stale = new TestStream();
            source.PendingFile.SetResult(new LoadedTrack(stale, "late", "", null));
            await pending;
            Check(stale.Released && !p.Playing && p.Index == (file ? 1 : 0), "late file never starts after cancel");
            source.PendingFile = null;
            await p.Toggle();
            Check(p.Title == "local" && !p.Busy && p.Index == (file ? 1 : 0), "retry same selection");
        }
    }
}
