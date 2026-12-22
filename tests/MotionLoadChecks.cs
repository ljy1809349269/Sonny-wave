using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using SonnyWave;
using Sample = EnduranceChecks.Sample;

// Exercise actual output, track changes and WPF redraws at the same time.
// Never create a desktop widget, play through client apps or touch a real library.
internal sealed class MotionLoadChecks(Widget w)
{
    const int Count = 3564;
    static readonly int[] rates = [30, 60, 90, 120, 144, 165, 240];
    readonly Face f = w.F;
    readonly Player p = w.P;
    readonly Shelf s = w.F.Shelf;
    int ticks, paints, targets, drags, switches, callbacks, rebuilds;
    Sample? baseline;
    readonly Stopwatch timer = Stopwatch.StartNew();

    static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Concurrent motion and playback: " + label);
    }

    static async Task Until(Func<bool> ready, string state)
    {
        var since = Stopwatch.StartNew();
        while (since.Elapsed.TotalSeconds < 6 && !ready()) await Task.Delay(15);
        Require(ready(), state);
    }

    void Draw()
    {
        var size = f.Dock.Bounds.Size;
        f.Measure(size);
        f.Arrange(new Rect(size));
        f.InvalidateVisual();
        f.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(f);
        image.Freeze();
        paints++;
    }

    void Step(int rate, bool over, int frames)
    {
        double dt = 1d / rate;
        for (int i = 0; i < frames; i++)
        {
            double angle = f.Motion.Angle;
            f.Player.Sample(p);
            f.Motion.Step(dt, false, f.Dark, p.Playing, p.Bands, f.Player.Progress);
            f.AdvanceDetails(dt);
            w.AdvancePanels(dt, over);
            double delta = f.Motion.Angle - angle;
            if (delta < 0) delta += 360;
            Require(delta <= 200 * dt + .0001, "motor phase");
            Require(!f.CardVisible || f.ListInkOpacity == 0, "simultaneous song and list text");
            if (f.ListInteractive && s.Frame is { } frame)
            {
                var close = frame.Place(new Point(514 - ShelfLayout.Left, 34));
                Require(w.Hit(close) == UiKey.Collapse, "moving list control");
                targets++;
            }
            ticks++;
        }
    }

    void MoveAcross(int rate, int held)
    {
        var area = w.ToolsArea;
        var at = w.PlayerOrigin;
        bool toRight = at.X + w.PlayerSize.Width / 2 < area.Left + area.Width / 2;
        var to = new Point(toRight ? area.Right - w.PlayerSize.Width - 22 : area.Left + 22, at.Y);
        double scale = DesktopLayer.Scale;
        Point Pointer(Point spot) => new((spot.X + 70) * scale, (spot.Y + 70) * scale);
        w.BeginWindowDrag(Pointer(at));
        w.TrackWindowDrag(Pointer(to));
        Step(rate, true, held);
        w.ReleaseWindowDrag();
        Step(rate, true, (int)Math.Ceiling(.55 * rate));
        Require(!w.Dragging && !f.Dock.Relocating && s.Amount == 1, "drop didn't finish");
        Require((w.PlayerOrigin - to).Length < .1, "unstable anchor");
        Require(s.Dock?.Side == (toRight ? VinylSide.Left : VinylSide.Right), "wrong side");
        drags++;
    }

    async Task Cycle(int index, BitmapSource cover)
    {
        await Until(() => p.Playing && !p.Busy && p.Cover != null, "ready");
        Require(p.Muted && p.Volume == 0 && !p.Linked && !w.IsVisible && w.DesktopHandle == IntPtr.Zero &&
            new WindowInteropHelper(w).Handle == IntPtr.Zero && !w.Frames.Running, "isolation");
        if (index % 8 == 0)
        {
            int parked = p.QueuePosition;
            w.SelectMode(true);
            Require(p.Linked && !p.Playing && p.Remote == null, "no external session");
            w.SelectMode(false);
            Require(!p.Linked && !p.Playing && p.QueuePosition == parked, "parked song lost");
            await p.Toggle();
            switches++;
        }
        if (index % 26 == 0) { w.RecoverMedia(false); rebuilds++; }
        if (index % 17 == 0) f.Dark = !f.Dark;
        int rate = rates[index % rates.Length];
        bool hover = index % 6 != 0;
        Step(rate, hover, rate / 2);
        w.OpenQueue();
        Step(rate, hover, (int)Math.Ceiling(rate * (index % 3 == 0 ? .067 : .157)));
        if (index % 7 == 0)
        {
            w.ToggleLibrary();
            Step(rate, hover, Math.Max(1, rate / 24));
            w.OpenQueue();
        }
        if (index % 2 == 0) MoveAcross(rate, index % 5);
        Draw();

        int before = p.QueuePosition;
        if (index % 12 == 7)
        {
            // Also exercise the natural end event while the queue is on screen.
            await p.Seek(.994);
            callbacks++;
        }
        else await p.Skip(1);
        await Until(() => p.Playing && !p.Busy && p.QueuePosition != before && p.Cover != null, "next track");
        Require(p.CloudQueue?.Count == Count && p.QueuePosition == (before + 1) % Count &&
            ReferenceEquals(p.Cover, cover), "queue, selection or cover");
        Require(s.Open && s.Count == Count && s.ActiveIndex == p.QueuePosition, "visible queue position");
        w.ToggleLibrary();
        Step(rate, hover, rate / 2 + 1);
        Require(!s.Open && s.Amount == 0 && (!f.CardVisible || hover), "panel returned on its own");
        Draw();
        await Task.Delay(290 + index % 7 * 16);
        Require(p.Seconds > .04 && p.Playing && p.Muted && p.Volume == 0 && p.DeviceUsage.Stalls == 0,
            "playback position, mute or stall");
    }

    void Report(int cycles)
    {
        var sample = Sample.Measure();
        baseline ??= sample;
        var start = baseline.Value;
        Console.WriteLine($"elapsed={timer.Elapsed.TotalSeconds:F1} cycles={cycles} natural={callbacks} drags={drags} " +
            $"modes={switches} rebinds={rebuilds} frames={ticks} drawn={paints} targets={targets} " +
            $"opens={p.DeviceUsage.Opens} stalls={p.DeviceUsage.Stalls} {sample}");
        Require(sample.Handles - start.Handles < 100 && sample.Gdi - start.Gdi < 20 && sample.User - start.User < 20 &&
            sample.Heap - start.Heap < 32L * 1024 * 1024 && sample.Private - start.Private < 96L * 1024 * 1024,
            "resource growth");
    }

    internal async Task Run(int rounds)
    {
        w.S.AutoConnect = w.S.LockPosition = w.S.SnapEdges = false;
        w.S.Desktop = true;
        w.S.Zoom = .64;
        w.S.Motion = f.Quality = MotionQuality.Smooth;
        w.SetLayout(PlayerLayout.HoverVinyl);
        w.Home();
        w.Top = w.ToolsArea.Top + (w.ToolsArea.Height - w.PlayerSize.Height) / 2;
        p.SetVolume(0); p.SetMuted(true);
        var folder = Path.GetFullPath(Path.Combine(".check", "motion-load-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        var wave = Path.Combine(folder, "music.wav");
        using (var study = new SeaGlass()) WaveFileWriter.CreateWaveFile(wave, study);
        File.Copy("assets/SeaGlass.png", Path.Combine(folder, "cover.png"));
        var songs = Enumerable.Range(1, Count).Select(i => new Song("Sea Glass · " + i, "Sonny wave", "Test", i.ToString(), wave)).ToList();
        Require(p.RestoreQueue(songs, 24, 0), "queue setup");
        await p.Toggle();
        await Until(() => p.Playing && p.Cover != null, "initial clip");
        var cover = p.Cover!;
        for (int i = 0; i < rounds; i++)
        {
            await Cycle(i, cover);
            if (i == 15 || i % 128 == 127 || i == rounds - 1) Report(i + 1);
        }
        await p.Toggle();
        Require(!p.Playing, "pause");
        Console.WriteLine($"OK {rounds} muted playlist changes during hover and drag");
    }
}
