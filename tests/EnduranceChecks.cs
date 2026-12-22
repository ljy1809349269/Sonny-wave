using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using SonnyWave;

internal static class EnduranceChecks
{
    [DllImport("user32.dll")]
    static extern uint GetGuiResources(IntPtr process, int flag);

    internal readonly record struct Sample(int Handles, int Gdi, int User, long Heap, long Private, long WorkingSet, double Cpu)
    {
        internal static Sample Measure(bool collect = true)
        {
            long heap = GC.GetTotalMemory(forceFullCollection: collect);
            using var p = Process.GetCurrentProcess();
            return new(p.HandleCount, (int)GetGuiResources(p.Handle, 0), (int)GetGuiResources(p.Handle, 1),
                heap, p.PrivateMemorySize64, p.WorkingSet64, p.TotalProcessorTime.TotalSeconds);
        }
    }

    static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    internal static void Frames(Motion motion, Shelf shelf, int cycle)
    {
        int rate = new[] { 30, 60, 90, 120, 144, 240 }[cycle % 6];
        var cd = (cycle & 1) != 0;
        bool dark = (cycle & 2) != 0;
        double dt = 1d / rate;
        for (int i = 0; i < rate * 5; i++)
        {
            double time = i * dt;
            double angle = motion.Angle, disc = motion.Mode;
            bool playing = time < 1.4;
            bool reversed = time is >= .12 and < .24;
            shelf.Open = time is < .13 or >= .28 and < 1.5;
            motion.Step(dt, cd ^ reversed, dark ^ reversed, playing, null, .55);
            shelf.Step(dt);
            double turn = (motion.Angle - angle + 360) % 360;
            Require(turn <= 200 * dt + .001 && Math.Abs(disc - motion.Mode) < 4 * dt &&
                motion.Lift is >= 0 and <= 1 && motion.Arm is >= 0 and <= 1 &&
                shelf.Amount is >= 0 and <= 1 && double.IsFinite(shelf.Scroll), "discontinuous motion");
        }
        Require(!motion.Active && motion.Speed == 0 && shelf.Amount == 0 && motion.Mode == (cd ? 1 : 0),
            "animations did not settle");
    }

    // No visible host window, login, network, active audio device, real library or global shortcuts.
    // Stress mode runs fixed cycles; soak mode spaces the same work out in real time.
    internal static async Task Run(Widget w, TimeSpan duration)
    {
        string folder = Path.GetFullPath(Path.Combine(".check", "endurance-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        var wave = Path.Combine(folder, "silent.wav");
        using (var file = new WaveFileWriter(wave, new WaveFormat(44100, 16, 1))) file.Write(new byte[88200], 0, 88200);
        var list = new MixList(MusicServices.Net, "11", "Fixture", 3564,
            Enumerable.Range(1, 3564).Select(i => new Song("item " + i, "artist", "album", i.ToString(), Online: i % 3 != 0, Cloud: true)).ToList());
        File.WriteAllText(Path.Combine(folder, "library.json"), JsonSerializer.Serialize(new MusicLibrary { Lists = [list] }));
        var store = new LibraryStore(folder);
        var library = store.Load();
        var writer = new LibraryWriter(store, library);
        var shelf = w.F.Shelf;
        w.F.Wallpaper = null;
        w.F.Measure(new Size(570, 750));
        w.F.Arrange(new Rect(0, 0, 570, 750));
        w.P.Files = [wave]; w.P.SetVolume(0); w.S.AutoConnect = false;
        var watch = Stopwatch.StartNew();
        bool quick = duration == TimeSpan.Zero;
        var sampleAt = TimeSpan.Zero;
        Sample? first = null;
        int round = 0;
        var start = DateTime.UtcNow;
        Console.WriteLine($"START offline stress={quick}, UTC={start:O}, seconds={duration.TotalSeconds:F0}");
        do
        {
            ++round;
            var song = list.Songs[(round * 31) % list.Songs.Count];
            var saved = await writer.Edit(copy => copy.Played(song));
            library = saved.Snapshot;
            Require(store.WrittenRows <= 80 && library.Recent.First().Id == song.Id, "unexpected history rewrite");
            shelf.Library = library;
            shelf.Select(0, library.Lists[0]);
            shelf.AvailableOnly = (round & 1) == 1;
            shelf.Refilter();
            Require(shelf.Count == (shelf.AvailableOnly ? 2376 : 3564), "filter count");
            shelf.Target = shelf.Limit;
            Require(w.P.Cue(library, song.Id), "cue failed");
            var current = w.P.CurrentCloud;
            w.SelectMode(true);
            Require(w.P.Linked && !w.P.Playing, "link handoff");
            w.SelectMode(false);
            Require(w.P.CurrentCloud == current && !w.P.Playing, "parked queue changed");
            await w.P.Open(0, false, .3);
            Require(!w.P.Busy && Math.Abs(w.P.Seconds - .3) < .04 && !w.P.Playing, "decoder/seek");
            w.F.Cd = (round & 1) != 0;
            w.F.Dark = (round & 2) != 0;
            Frames(w.F.Motion, shelf, round);
            Require(!w.Frames.Running && !w.IsVisible && shelf.Scroll == shelf.Limit, "hidden view retained timer or lost end of list");
            shelf.Amount = 1;
            w.F.InvalidateVisual(); w.F.UpdateLayout();
            var shot = new RenderTargetBitmap(570, 750, 96, 96, PixelFormats.Pbgra32);
            shot.Render(w.F);
            byte[] pixel = new byte[4];
            shot.CopyPixels(new Int32Rect(124, 132, 1, 1), pixel, 4, 0);
            Require(pixel[3] > 0, "blank render");
            shelf.Amount = 0;
            if (round == 1 || round == 12 || (quick ? round % 60 == 0 : watch.Elapsed >= sampleAt))
            {
                var sample = Sample.Measure();
                Console.WriteLine($"t={watch.Elapsed.TotalSeconds:F0}s cycle={round} {sample}");
                if (round >= 12) first ??= sample;
                var reloaded = store.ReadOnly();
                Require(LibraryRows.Equivalent(library, reloaded), "database changed on round trip");
                sampleAt = watch.Elapsed + TimeSpan.FromMinutes(15);
            }
            if (!quick && round >= 12 && watch.Elapsed < duration)
            {
                var remaining = duration - watch.Elapsed;
                await Task.Delay(remaining < TimeSpan.FromSeconds(45) ? remaining : TimeSpan.FromSeconds(45));
            }
        } while (quick ? round < 180 : watch.Elapsed < duration);
        await writer.Finish();
        w.P.Dispose();
        Require(LibraryRows.Equivalent(library, store.ReadOnly()), "final reopen");
        var last = Sample.Measure();
        Console.WriteLine($"END seconds={watch.Elapsed.TotalSeconds:F1}, cycles={round}, {last}");
        if (first is Sample initial)
        {
            Require(last.Handles - initial.Handles < 100 && last.Gdi - initial.Gdi < 20 && last.User - initial.User < 20,
                "unexpected persistent handle growth");
            Require(last.Heap - initial.Heap < 32L * 1024 * 1024, "unexpected retained heap growth");
        }
        Console.WriteLine("OK repeated 3564-song queue and filter, SQLite reopen, local seek, frame continuity and resource bounds");
    }
}
