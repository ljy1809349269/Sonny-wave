using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

// Each case advances the actual widget with synthetic input, in memory only.
internal static partial class TransitionChecks
{
    static readonly List<string> errors = [];
    static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "OK " : "FAILED ") + name);
        if (!ok) errors.Add(name);
    }

    static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    static void Step(Widget w, bool over, int frames = 60, double dt = 1d / 120)
    {
        for (int i = 0; i < frames; i++) w.AdvancePanels(dt, over);
    }
    static void Home(Widget w)
    {
        var s = w.F.Shelf;
        s.Open = false; s.Settle();
        w.F.Dock.Reset(s);
        w.Home();
        var area = w.ToolsArea;
        w.Top = area.Top + (area.Height - w.PlayerSize.Height) / 2;
        w.F.NoticeLife = w.F.VolumeLife = 0;
        w.F.Hover = UiKey.Outside;
        w.F.Motion.Static(false, true, false, 0);
    }

    static void Capture(Widget w, DrawingContext dc, int frame)
    {
        var f = w.F;
        var scene = new Size(w.Width, w.Height);
        f.Measure(scene); f.Arrange(new Rect(scene));
        f.InvalidateVisual(); f.UpdateLayout();
        var view = new RenderTargetBitmap((int)Math.Ceiling(scene.Width), (int)Math.Ceiling(scene.Height), 96, 96, PixelFormats.Pbgra32);
        view.Render(f);
        const int width = 546, height = 326;
        double left = frame % 2 * width, top = frame / 2 * height;
        var tile = new Rect(left, top, width, height);
        dc.PushClip(new RectangleGeometry(tile));
        dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(72, 124, 170), Color.FromRgb(15, 45, 76), 32), null, tile);
        var b = f.Dock.Bounds;
        var size = w.S.Zoom;
        dc.DrawImage(view, new Rect(left + width - 17 - (248 - b.Left) * size,
            top + height / 2 - (124 - b.Top) * size, view.PixelWidth, view.PixelHeight));
        dc.Pop();
    }

    static void Flush(DrawingVisual panel, string name)
    {
        var bitmap = new RenderTargetBitmap(1092, 978, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(".check");
        using var stream = File.Create(Path.Combine(".check", name + ".png"));
        png.Save(stream);
    }

    static void Handoffs(Widget w)
    {
        var s = w.F.Shelf;
        Home(w);
        w.OpenQueue();
        int flash = 0, ghosts = 0;
        var panel = new DrawingVisual();
        using (var dc = panel.RenderOpen())
        {
            int n = 0;
            for (int i = 1; i <= 60; i++)
            {
                Step(w, false, 1);
                if (w.F.CardVisible && w.F.Pose.Opacity > .01) flash++;
                var close = s.Frame!.Value.Place(new(514 - ShelfLayout.Left, 34));
                if (s.Amount < .34 && w.Hit(close) == UiKey.Collapse) ghosts++;
                if (i is 2 or 4 or 6 or 8 or 11 or 28) Capture(w, dc, n++);
            }
        }
        Flush(panel, "motion-direct");
        Check(flash == 0, $"shortcut from idle reveals only queue, card leaks {flash} frames");
        Check(ghosts == 0, $"faint queue never receives close, ghost hits {ghosts}");
        w.ToggleLibrary();
        int rebound = 0;
        for (int i = 0; i < 92; i++)
        {
            Step(w, false, 1);
            if (w.F.CardVisible && w.F.Pose.Opacity > .10) rebound++;
        }
        Check(rebound == 0, $"closing outside never re-opens song card, stray {rebound} frames");
        Home(w);
        Step(w, true);
        panel = new DrawingVisual();
        using (var dc = panel.RenderOpen())
        {
            Capture(w, dc, 0); w.OpenQueue();
            int n = 1;
            for (int i = 1; i <= 60; i++)
            {
                Step(w, true, 1);
                if (i is 3 or 5 or 7 or 9 or 28) Capture(w, dc, n++);
            }
        }
        Flush(panel, "motion-switch");
        w.ToggleLibrary(); Step(w, true);
        Check(w.F.CardVisible && w.F.CardAmount == 1, "deliberate close under pointer returns to song");
    }
    static void FastDrop(Widget w, bool queue, int queueFrames = 60)
    {
        Home(w);
        var f = w.F;
        var s = f.Shelf;
        var area = w.ToolsArea;
        w.Left = area.Right - w.PlayerSize.Width - 24 + f.Dock.Bounds.X * w.S.Zoom;
        w.Top = area.Top + (area.Height - w.PlayerSize.Height) / 2;
        Step(w, true);
        if (queue) { w.OpenQueue(); Step(w, true, queueFrames); }
        var start = w.PlayerOrigin;
        var end = new Point(area.Left + 24, start.Y);
        var side = (queue ? s.Dock : f.Dock.Info)!.Value.Side;
        double dpi = DesktopLayer.Scale;
        Point At(Point p) => new((p.X + 75) * dpi, (p.Y + 80) * dpi);
        w.BeginWindowDrag(At(start));
        w.TrackWindowDrag(At(end));
        Step(w, true, 3);
        w.ReleaseWindowDrag();
        int flips = 0, rebound = 0;
        double PreviousVisibility() => queue ? s.Amount : f.CardAmount;
        var old = PreviousVisibility();
        for (int i = 0; i < 120; i++)
        {
            var panel = queue ? s.Dock : f.Dock.Info;
            var visibility = PreviousVisibility();
            if (queue && f.CardVisible && f.Pose.Opacity * f.SongLayerOpacity > .05) rebound++;
            if (panel != null)
            {
                if (panel.Value.Side != side && Math.Min(old, visibility) > .08) flips++;
                side = panel.Value.Side;
            }
            Require((w.PlayerOrigin - end).Length < .1, "release moved the vinyl anchor");
            old = visibility;
            Step(w, true, 1);
        }
        Check(flips == 0 && rebound == 0 && side == VinylSide.Right && PreviousVisibility() == 1,
            $"fast cross-screen drop, queue={queue} at frame {queueFrames}, visible side flips {flips}, stray card frames {rebound}");
    }

    static void SeekTrack(Widget w)
    {
        Home(w);
        w.SetLayout(PlayerLayout.Full);
        var f = w.F;
        f.Quality = MotionQuality.Smooth; f.Dark = false; f.Cd = false;
        f.Motion.Static(false, false, false, 0);
        int[] Render()
        {
            var size = new Size(570, 290);
            f.Measure(size); f.Arrange(new Rect(size)); f.InvalidateVisual(); f.UpdateLayout();
            var surface = new RenderTargetBitmap(570, 290, 96, 96, PixelFormats.Pbgra32);
            surface.Render(f);
            var result = new int[570 * 290];
            surface.CopyPixels(result, 570 * 4, 0);
            return result;
        }
        f.Heat[UiKey.Seek] = 0; f.Seeking = null;
        var rest = Render();
        int samples = 0, misses = 0, overlap = 0;
        foreach (double progress in new[] { .0, .127, .25, .485, .5, .82, 1 })
        {
            f.Seeking = progress;
            var frame = Render();
            for (int y = 167; y < 181; y++)
                for (int x = 285; x <= 533; x++)
                {
                    if (frame[y * 570 + x] == rest[y * 570 + x]) continue;
                    samples++;
                    int hit = w.Hit(new Point(x + .5, y + .5));
                    if (hit != UiKey.Seek) misses++;
                    if (hit is UiKey.Play or UiKey.Next or UiKey.Previous) overlap++;
                }
        }
        f.Seeking = null;
        Check(samples > 2000 && misses == 0, $"painted seek track and knobs: {samples} pixels, {misses} misses including {overlap} transport overlaps");
        w.SetLayout(PlayerLayout.HoverVinyl);
    }

    static void Interrupted(Widget w)
    {
        Home(w);
        Step(w, true);
        var f = w.F; var s = f.Shelf;
        w.OpenQueue();
        Step(w, false, 14);
        Require(s.Amount > .80 && s.Amount < 1 && !f.CardVisible, "incomplete opening");
        w.ToggleLibrary();
        int flashes = 0;
        for (int i = 0; i < 95; i++)
        {
            Step(w, false, 1);
            if (f.CardVisible && f.Pose.Opacity > .08) flashes++;
        }
        Check(flashes == 0, $"close before settle must not bring card back: {flashes} stray frames");
    }

    internal static Task Run(Widget w)
    {
        w.S.AutoConnect = false; w.S.Desktop = true; w.S.LockPosition = w.S.SnapEdges = false;
        w.S.Motion = MotionQuality.Smooth;
        w.P.SetMuted(true); w.P.SetVolume(0);
        w.SetLayout(PlayerLayout.HoverVinyl);
        w.S.Zoom = .64;
        var f = w.F;
        f.Dark = true;
        string[] names = ["枫叶漂流", "暮色渐浓", "别处", "失重的夏日", "远行", "月光明信片"];
        var entries = names.Select((x, i) => new Song(x, "Sea Glass", "Sonny wave", (i + 1).ToString(), Cloud: true, Online: true)).ToList();
        Require(w.P.RestoreQueue(entries, 0, 0), "fixture");
        w.Sync();
        Handoffs(w);
        Interrupted(w);
        SeekTrack(w);
        LongTitles();
        CompactTransitions(w);
        HandoffCadence(w);
        Cadence(w);
        FastDrop(w, false); FastDrop(w, true);
        FastDrop(w, true, 7); FastDrop(w, true, 16);
        Home(w);
        Step(w, true, 4);
        Step(w, false, 15);
        Check(f.Dock.Amount < .1, $"brief flyby should not finish opening, phase={f.Dock.Amount:F2}");
        Require(!w.IsVisible && w.DesktopHandle == IntPtr.Zero && new WindowInteropHelper(w).Handle == IntPtr.Zero &&
            !w.Frames.Running && w.P.Muted && w.P.Volume == 0, "isolated test only");
        if (errors.Count != 0) throw new InvalidOperationException($"{errors.Count} transition failures");
        return Task.CompletedTask;
    }
}
