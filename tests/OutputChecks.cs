using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using NAudio.Wave;
using SonnyWave;

internal static class OutputChecks
{
    // A deterministic audio sink. It can claim to be playing without asking
    // for more frames and can deliver a delayed completion from the previous song.
    sealed class Sink : IWavePlayer
    {
        internal bool Released, HoldStop;
        internal IWaveProvider? Input;
        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; } = 1;
        public WaveFormat OutputWaveFormat => Input!.WaveFormat;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public void Init(IWaveProvider provider) => Input = provider;
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop()
        {
            if (PlaybackState == PlaybackState.Stopped) return;
            PlaybackState = PlaybackState.Stopped;
            if (!HoldStop) Finish();
        }
        internal void Finish()
        {
            PlaybackState = PlaybackState.Stopped;
            PlaybackStopped?.Invoke(this, new StoppedEventArgs());
        }
        internal void Pull()
        {
            var samples = new byte[8192];
            Require(Input?.Read(samples, 0, samples.Length) == samples.Length && Array.TrueForAll(samples, b => b == 0), "silent sink");
        }
        public void Dispose() => Released = true;
    }

    static readonly byte[] Silence = new byte[48000 * 2 * 20];
    static WaveStream Track(int rate = 44100, int channels = 1) =>
        new RawSourceWaveStream(new MemoryStream(Silence, 0, rate * channels * 20, false), new WaveFormat(rate, 16, channels));
    static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static void PausedPosition()
    {
        var sink = new Sink();
        using var output = new AudioOutput(action => action(), () => sink);
        output.SetMuted(true);
        output.Load(Track());
        output.Start();
        sink.Pull();
        output.Pause();
        var paused = output.Seconds;
        // An output buffer already requested by the worker can finish after
        // Pause returns. Its samples are queued, not yet heard by the user.
        sink.Pull();
        Require(!output.Playing && paused > 0 && output.Seconds == paused,
            $"late output buffer moved paused playhead by {(output.Seconds-paused)*1000:F1} ms");
        output.Seek(2.5);
        Require(Math.Abs(output.Seconds-2.5)<.001 && !output.Playing, "paused seek did not update the card");
        output.Start();
        sink.Pull();
        Require(output.Playing && output.Seconds>2.5, "playhead remained frozen on resume");
        output.Pause();
        output.Reset();
        output.Load(Track());
        Require(output.Seconds == 0, "pause position leaked to a new track");
        Console.WriteLine("OK late buffer, paused seek, resume and replacement playhead");
    }

    static void Ordering()
    {
        var work = new Queue<Action>();
        var opened = new List<Sink>();
        using var output = new AudioOutput(work.Enqueue, () => { var s = new Sink(); opened.Add(s); return s; });
        output.SetVolume(0); output.SetMuted(true);
        int ended = 0;
        output.Ended = _ => ended++;
        for (int i = 0; i < 700; i++)
        {
            output.Load(Track(), 0);
            output.Start();
            opened[0].Pull();
            if (i % 5 == 0) { output.Pause(); output.Start(); }
            if (i % 2 == 0) opened[0].Finish();
            output.Reset();
            if (i % 7 == 0) while (work.TryDequeue(out var callback)) callback();
        }
        while (work.TryDequeue(out var callback)) callback();
        Require(output.DeviceOpens == 1 && ended == 0 && !output.Loaded && !opened[0].Released, "same-format handoffs");
        output.Load(Track(48000, 2), 0); output.Start();
        Require(opened.Count == 2 && opened[0].Released && opened[1].OutputWaveFormat.SampleRate == 48000, "format mismatch");
        var previous = opened[1];
        previous.HoldStop = true;
        output.Reset(); output.Load(Track(48000, 2), 0); output.Start();
        Require(previous.Released && opened.Count == 3, "reused device before worker returned");
        previous.Finish();
        while (work.TryDequeue(out var callback)) callback();
        Require(ended == 0 && output.Playing && output.Muted, "superseded completion");
        opened[2].Finish();
        while (work.TryDequeue(out var callback)) callback();
        Require(ended == 1 && !output.Playing, "current completion lost");
        output.Dispose();
        Require(opened.TrueForAll(s => s.Released), "output not released");
        Console.WriteLine("OK 700 same-format handoffs, format changes, delayed and current worker completions");
    }

    static async Task Until(Func<bool> predicate, string label)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate() && watch.Elapsed < TimeSpan.FromSeconds(7)) await Task.Delay(25);
        Require(predicate(), label);
    }

    static async Task Stall(Dispatcher dispatcher, bool failAgain)
    {
        var sinks = new List<Sink>();
        var output = new AudioOutput(a => dispatcher.BeginInvoke(a), () =>
        {
            var s = new Sink();
            sinks.Add(s);
            return s;
        });
        using var transport = new IndependentPlayback(output, new TrackProvider(MusicSources.Shared.NetEase));
        output.SetMuted(true); output.SetVolume(0);
        var messages = new List<string>();
        transport.Feedback = messages.Add;
        output.Load(Track(), 2.25);
        output.Start();
        sinks[0].Pull();
        double position = output.Seconds;
        await Until(() => sinks.Count == 2, "silent device not recovered");
        Require(sinks[0].Released && output.Playing && output.Muted && output.Volume == 0 &&
            Math.Abs(output.Seconds - position) < .001 && output.Stalls == 1, "failed to resume at original position");
        if (failAgain)
        {
            await Until(() => !output.Playing, "repeated stall did not stop");
            Require(output.Stalls == 2 && messages.Count == 1 && sinks.Count == 2 && output.Loaded,
                "unbounded reconnects or lost decoder");
            await transport.Toggle();
            sinks[2].Pull();
            Require(output.Playing && output.Seconds > position && output.Muted, "manual restart");
        }
        else
        {
            for (int i = 0; i < 14; i++) { sinks[1].Pull(); await Task.Delay(220); }
            Require(output.Stalls == 1 && messages.Count == 0 && output.Seconds > position && sinks.Count == 2,
                "muted advancing output taken for stall");
            await transport.Toggle();
            await Task.Delay(2650);
            Require(output.Stalls == 1 && sinks.Count == 2 && !output.Playing, "paused audio restarted");
        }
    }

    static async Task DeviceSwitch(Dispatcher dispatcher)
    {
        bool available = true;
        var output = new AudioOutput(a => dispatcher.BeginInvoke(a), () =>
            available ? new Sink() : throw new IOException("simulated missing endpoint"));
        using var transport = new IndependentPlayback(output, new TrackProvider(MusicSources.Shared.NetEase));
        output.SetMuted(true); output.SetVolume(0);
        output.Load(Track(), 2.25);
        output.Start();
        for (int i=0;i<128;i++)
        {
            long now = 20000 * (i+1);
            available = false;
            Require(!transport.RecoverOutput(at:now) && !output.Playing && output.Loaded, "lost endpoint and decoder");
            Require(!transport.RecoverOutput(at:now+6500), "missing endpoint became available");
            if (i%3 == 1) transport.Park();
            available = true;
            Require(transport.RecoverOutput(at:now + (i%3 == 2 ? 8001 : 7500)), "replacement endpoint");
            Require(output.Playing==(i%3==0) && Math.Abs(output.Seconds-2.25)<.001 && output.Muted,
                "output deadline extended or paused player started");
            if (!output.Playing) await transport.Toggle();
        }
        Console.WriteLine("OK 128 simulated device handoffs with missing endpoints, parking, expiry and held positions");
    }

    static async Task Idle(Dispatcher dispatcher)
    {
        var sink = new Sink();
        using var output = new AudioOutput(a => dispatcher.BeginInvoke(a), () => sink);
        output.SetVolume(0); output.SetMuted(true);
        output.Load(Track(), 0);
        output.Start();
        output.Reset();
        await Task.Delay(1000);
        Require(!sink.Released && !output.Loaded && !output.Playing && output.Bands == null,
            "idle device should retain neither decoder nor meter");
        await Task.Delay(13500);
        await Until(() => sink.Released, "idle output not released");
        Require(output.Stalls == 0, "idle sink reported as a stall");
        Console.WriteLine("OK idle output released without retaining its decoder");
    }

    internal static async Task Run(Widget w)
    {
        PausedPosition();
        Ordering();
        await DeviceSwitch(w.Dispatcher);
        await Task.WhenAll(Stall(w.Dispatcher, false), Stall(w.Dispatcher, true), Idle(w.Dispatcher));
        Console.WriteLine("OK stalled device rebuilds once at the same position, pause respected, persistent failure permits a manual retry");

        using var real = new AudioOutput(a => w.Dispatcher.BeginInvoke(a));
        real.SetMuted(true); real.SetVolume(0);
        int done = 0;
        real.Ended = e => { if (e == null) done++; };
        for (int i = 0; i < 12; i++)
        {
            real.Load(Track(), 9.88);
            real.Start();
            await Until(() => done > i, "natural decoder end");
            real.Reset();
        }
        Require(real.DeviceOpens == 1 && real.Stalls == 0 && real.Muted && done == 12, "real device was not reused");
        Console.WriteLine("OK 12 natural endings on one muted output");
    }
}
