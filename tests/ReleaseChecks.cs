using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Wave;
using SonnyWave;
using Sample = EnduranceChecks.Sample;

internal static class ReleaseChecks
{
    const int Count = 3564;
    static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    // All decoder inputs, the playlist, queue, artwork and settings stay inside this
    // test's directory. Non-cloud items cannot issue any fallback media requests.
    static string Prepare()
    {
        string folder = Path.GetFullPath(Path.Combine(".check", "rc-endurance-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        string wave = Path.Combine(folder, "meter.wav");
        using (var study = new SeaGlass()) WaveFileWriter.CreateWaveFile(wave, study);
        File.Copy("assets/SeaGlass.png", Path.Combine(folder, "cover.png"));
        var songs = Enumerable.Range(1, Count)
            .Select(i => new Song("Sea Glass " + i, "Sonny wave", "Study", i.ToString(), wave)).ToList();
        var db = new LibraryStore(folder);
        var value = db.Load();
        value.Lists = [new(MusicServices.Net, "777", "Fixture", Count, songs)];
        value.Queue = songs.ToList();
        db.Save(value);
        var settings = new SettingsStore(folder);
        settings.Load();
        Require(settings.Save(new Settings { Muted = true, Volume = 0, AutoConnect = false, QueueIndex = 123 }),
            "fixture settings not writable");
        return folder;
    }

    static async Task WaitFor(Func<bool> predicate, string name)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(6)) await Task.Delay(40);
        Require(predicate(), name);
    }

    static void Draw(Widget w, int cycle)
    {
        var s = w.F.Shelf;
        s.Select(0, s.Library.Lists[0]);
        s.Filter = "Sea Glass 3";
        s.Refilter();
        Require(s.Count > 500 && s.Count < Count, "filter");
        s.Filter = "";
        s.Refilter();
        Require(s.Count == Count, "clear filter");
        s.Target = s.Limit;
        w.F.Cd = (cycle & 1) != 0; w.F.Dark = (cycle & 2) != 0;
        EnduranceChecks.Frames(w.F.Motion, s, cycle);
        Require(!w.Frames.Running && !w.IsVisible && !s.Open && s.Scroll == s.Limit, "hidden renderer / list anchor");
        w.F.Player.Sample(w.P);
        _ = ExperienceChecks.Snapshot(w.F);
    }

    internal static async Task Run(TimeSpan duration)
    {
        string folder = Prepare();
        var w = new Widget(true, folder);
        var p = w.P;
        var start = DateTime.UtcNow;
        int advances = 0, cycles = 0, reconnects = 0, rebinds = 0, index = -1, previous = -1;
        int interactionPasses = 0;
        double savedSeconds = 0;
        var watch = Stopwatch.StartNew();
        Console.WriteLine($"START {start:O} pid={Environment.ProcessId} target={duration.TotalSeconds:F0}s muted local audio, hidden WPF, synthetic SQLite queue");
        // Observe the production player's natural end callback as well as active skips.
        p.Changed += () =>
        {
            if (p.Playing && !p.Linked && previous != p.QueuePosition)
            {
                if (previous >= 0) advances++;
                previous = p.QueuePosition;
            }
        };
        try
        {
            await w.Initialize();
            Require(!p.Playing && !p.Linked && p.Muted && p.Volume == 0 && !w.S.AutoConnect &&
                p.QueuePosition == 123 && p.CloudQueue?.Count == Count, "startup");
            await p.Toggle();
            await WaitFor(() => p.Cover != null, "initial album artwork");
            var shared = p.Cover;
            Require(p.Playing && shared is { IsFrozen: true } && p.Duration > 45, "silent start");
            await p.Seek(.993);
            await WaitFor(() => p.Playing && p.QueuePosition == 124, "natural track advance");
            Require(p.DeviceUsage.Opens == 1, "matching tracks should reuse the output");
            // Only actual elapsed playback counts. Pauses or system suspend cannot
            // replace the cycles with a jump of the system clock.
            TimeSpan covered = TimeSpan.Zero;
            var interval = TimeSpan.FromSeconds(30);
            var heartbeat = TimeSpan.Zero;
            Sample? baseline = null;
            while (true)
            {
                await WaitFor(() => p.Playing && !p.Busy && p.Cover != null, "audio or cover stopped");
                Require(!p.Linked && p.Muted && p.Volume == 0 && ReferenceEquals(p.Cover, shared) && p.CloudQueue?.Count == Count,
                    "silence / queue / artwork lost");
                if (cycles < 3 || cycles % 8 == 0)
                {
                    var parked = p.QueuePosition;
                    w.SelectMode(true);
                    Require(p.Linked && !p.Playing && p.Remote == null, "disconnected mode");
                    w.SelectMode(false);
                    Require(!p.Linked && !p.Playing && p.QueuePosition == parked, "parked selection changed");
                    await p.Toggle();
                    Require(p.Playing && p.Muted, "resume");
                    reconnects++;
                }
                if (cycles < 3 || cycles % 30 == 0)
                {
                    w.RecoverMedia(false);
                    Require(p.Playing && p.Muted && p.Bands != null, "output rebind");
                    rebinds++;
                }
                if (cycles < 3 || cycles % 6 == 0) await p.Skip(1);
                if (cycles % 11 == 0) await p.Seek(.32);
                Draw(w, cycles);
                if (cycles < 3 || cycles % 20 == 0)
                {
                    await InteractionChecks.Endurance(w, interactionPasses);
                    await QQImportChecks.Endurance(w);
                    await RecommendationChecks.WhilePlaying(w);
                    await VinylChecks.Endurance(w);
                    interactionPasses++;
                }
                ++cycles;
                if (cycles == 3 || covered >= heartbeat)
                {
                    var sample = Sample.Measure(collect: cycles == 3);
                    if (cycles == 3) baseline = sample;
                    var fromDisk = new LibraryStore(folder).ReadOnly();
                    Require(fromDisk.Queue.Count == Count && fromDisk.Lists.Single().Songs.SequenceEqual(fromDisk.Queue),
                        "queue changed on disk");
                    Console.WriteLine($"UTC={DateTime.UtcNow:O} t={watch.Elapsed.TotalSeconds:F1}s tested={covered.TotalSeconds:F1}s cycles={cycles} changes={advances} handoffs={reconnects} rebinds={rebinds} controls={interactionPasses} opens={p.DeviceUsage.Opens} stalls={p.DeviceUsage.Stalls} {sample}");
                    heartbeat = covered + TimeSpan.FromMinutes(15);
                }
                var wait = cycles < 4 ? TimeSpan.FromMilliseconds(450) : interval;
                if (duration - covered < wait) wait = duration - covered;
                if (wait <= TimeSpan.Zero) break;
                int before = p.QueuePosition;
                double seconds = p.Seconds;
                var wall = watch.Elapsed;
                await Task.Delay(wait);
                await WaitFor(() => p.Playing && !p.Busy, "stalled between samples");
                if (wait.TotalSeconds >= .3)
                {
                    var delta = p.Seconds - seconds + (p.QueuePosition != before ? p.Duration : 0);
                    Require(delta > .05, "playback position stalled");
                    // A long machine sleep cannot count towards the requested run.
                    if (delta < wait.TotalSeconds - .75) wait = TimeSpan.FromSeconds(delta);
                }
                covered += watch.Elapsed - wall < wait ? watch.Elapsed - wall : wait;
                if (covered >= duration) break;
            }
            Require(watch.Elapsed >= duration, "shortened endurance test");
            await p.Toggle();
            Require(!p.Playing && !p.Busy, "final pause");
            index = p.QueuePosition; savedSeconds = p.Seconds;
            w.Save();
            var last = Sample.Measure();
            Console.WriteLine($"END {DateTime.UtcNow:O} seconds={watch.Elapsed.TotalSeconds:F1} tested={covered.TotalSeconds:F1} cycles={cycles} changes={advances} handoffs={reconnects} rebinds={rebinds} controls={interactionPasses} opens={p.DeviceUsage.Opens} stalls={p.DeviceUsage.Stalls} {last}");
            Require(p.DeviceUsage.Opens <= rebinds + 3 + cycles / 4 && p.DeviceUsage.Stalls == 0,
                "too many device opens or a stalled output");
            if (baseline is Sample initial)
            {
                Require(last.Handles - initial.Handles < 100 && last.Gdi - initial.Gdi < 20 && last.User - initial.User < 20,
                    "unexpected handle growth");
                Require(last.Heap - initial.Heap < 32L * 1024 * 1024, "unexpected live heap growth");
                Require(last.Private - initial.Private < 96L * 1024 * 1024, "unexpected private memory growth");
            }
        }
        finally { w.Close(); }
        var reopened = new Widget(true, folder);
        try
        {
            await reopened.Initialize();
            var player = reopened.P;
            Require(!player.Playing && !player.Linked && player.Muted && player.QueuePosition == index &&
                player.CloudQueue?.Count == Count && Math.Abs(player.Seconds - savedSeconds) < .1 &&
                reopened.F.Shelf.Library.Recent.Count > 0, "restart lost queue, progress, silence or history");
        }
        finally { reopened.Close(); }
        Console.WriteLine("OK muted audio endurance, natural advance, reconnect, output rebind, frame continuity, resource bounds, queue and paused restart");
    }
}
