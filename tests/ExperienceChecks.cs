using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static class ExperienceChecks
{
    static void Check(bool result, string what)
    {
        if (!result) throw new InvalidOperationException(what);
        Console.WriteLine("OK " + what);
    }

    internal static BitmapSource Snapshot(Face face)
    {
        int width = (int)face.DesignWidth, height = (int)face.DesignHeight;
        face.Measure(new Size(width, height));
        face.Arrange(new Rect(0, 0, width, height));
        face.InvalidateVisual();
        face.UpdateLayout();
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(face);
        bmp.Freeze();
        return bmp;
    }
    static void Save(Visual visual, int width, int height, string name)
    {
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(".check", name + ".png")); png.Save(stream);
    }
    static void Strip(bool cd)
    {
        using var player = new Player(action => action());
        var f = new Face(player) { Cd = cd };
        var motion = f.Motion;
        motion.Snap(cd, false);
        for (int i = 0; i < 150; i++) motion.Step(1d / 60, cd, false, true, null, .5);
        var panel = new DrawingVisual();
        double before = motion.Angle;
        using (var dc = panel.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(154, 200, 240)), null, new Rect(0, 0, 4 * 290, 3 * 290));
            motion.ChangeRecord();
            int slot = 0;
            for (int i = 0; i < 120; i++)
            {
                motion.Step(1d / 60, cd, false, true, null, 0);
                if (i == 17) { var state = motion.Exchange; motion.ChangeRecord(); if (state != motion.Exchange) throw new Exception("skip reset"); }
                if ((motion.Angle - before + 360) % 360 > 200d / 60 + .001 || motion.Travel > .12 && motion.Lift > .12)
                    throw new Exception("needle still touching departing record or discontinuity");
                before = motion.Angle;
                if (i is 0 or 6 or 12 or 16 or 20 or 24 or 28 or 32 or 38 or 44 or 54 or 96)
                {
                    var rect = new Rect(290 * (slot % 4), 290 * (slot / 4), 290, 290);
                    dc.PushClip(new RectangleGeometry(rect));
                    dc.DrawImage(Snapshot(f), new Rect(rect.X, rect.Y, 570, 290));
                    dc.Pop(); slot++;
                }
            }
        }
        Check(motion.Exchange == 1 && motion.Speed > (cd ? 45 : 199) && (cd || motion.Lift > .99), "disc transfer settles " + cd);
        Save(panel, 1160, 870, cd ? "swap-cd" : "swap-vinyl");
    }

    static void Layouts()
    {
        using var player = new Player(action => action());
        var f = new Face(player);
        var panel = new DrawingVisual();
        using (var dc = panel.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(172, 215, 249), Color.FromRgb(66, 129, 200), 69), null, new Rect(0, 0, 890, 608));
            for (int i = 0; i < 4; i++)
            {
                f.Cd = i >= 2; f.Dark = i % 2 == 1; f.Motion.Snap(f.Cd, f.Dark);
                f.Layout = PlayerLayout.Mini;
                dc.DrawImage(Snapshot(f), new Rect(25 + i % 2 * 430, 14 + (i / 2) * 141, 410, 130));
            }
            f.Layout = PlayerLayout.Disc;
            for (int i = 0; i < 3; i++)
            {
                f.Cd = i == 1; f.Dark = false; f.Motion.Snap(f.Cd, false);
                f.Controls = i == 2 ? 1 : 0;
                dc.DrawImage(Snapshot(f), new Rect(33 + i * 288, 318, 248, 248));
            }
        }
        Save(panel, 890, 608, "compact");
    }

    internal static void RenderOnly()
    {
        Directory.CreateDirectory(".check");
        var aqua = AlbumPalette.Choose([190, 171, 22, 255]);
        Check((aqua & 255) > (aqua >> 16) && AlbumPalette.Choose([55, 55, 55, 255]) == 0x8192a7, "cover hues and neutral fallback");
        var monitor = new Rect(-1920, -180, 1920, 1040);
        var size = new Size(456, 232);
        var spot = DesktopGeometry.Place(monitor, size, new Point(-1911, -166), true);
        Check(spot == monitor.TopLeft, "snap on negative-coordinate screen");
        var saved = DesktopGeometry.Remember("second", monitor, size, new Point(-456, 628));
        var scaled = new Rect(-1280, -120, 1280, 700);
        Check(DesktopGeometry.Restore(saved, scaled, size) == new Point(-456, 348), "relative 100 to 150 percent monitor geometry");
        Layouts(); Strip(false); Strip(true);
    }

    internal static async Task Run(Widget w)
    {
        RenderOnly();
        w.StartWidget();
        w.P.SetMuted(true);
        var f = w.F;
        foreach (var layout in new[] { PlayerLayout.Mini, PlayerLayout.Disc, PlayerLayout.Full })
        {
            w.SetLayout(layout);
            f.Controls = 1;
            Console.WriteLine($"Layout {f.Layout}, target {layout}, zoom {w.S.Zoom}, width {w.Width}/{f.DesignWidth}, hits {string.Join(",", Enumerable.Range(0, 3).Select(i => w.Hit(new Point(f.ButtonX(i), f.ButtonY))))}");
            Check(f.Layout == layout && Math.Abs(w.Width - f.DesignWidth * w.S.Zoom) <= .55 &&
                Enumerable.Range(0, 3).All(i => w.Hit(new Point(f.ButtonX(i), f.ButtonY)) == i), "controls match " + layout);
            w.ToggleLibrary();
            await Task.Delay(740);
            Check(f.Layout == PlayerLayout.Full && f.Shelf.Open && f.Shelf.Amount == 1, "expand from " + layout);
            w.ToggleLibrary();
            await Task.Delay(760);
            Check(f.Layout == layout && f.Shelf.Amount == 0 && Math.Abs(w.Height - f.DesignHeight * w.S.Zoom) <= .55, "return to " + layout);
        }
        w.S.Motion = MotionQuality.Off;
        w.Switch(); w.Theme();
        await Task.Delay(310);
        Check(f.Motion.Mode == (f.Cd ? 1 : 0) && f.Motion.Theme == (f.Dark ? 1 : 0), "instant theme and turntable without motion");
        await w.P.Open(0, true);
        await Task.Delay(360);
        double fixedAngle = f.Motion.Angle;
        await Task.Delay(420);
        Check(f.Motion.Angle == fixedAngle && f.Player.Seconds > .2, "no-motion clock advances without rotation");
        await w.P.Toggle();
        w.S.Motion = MotionQuality.Economy; w.Wake();
        await Task.Delay(550);
        Check(!w.Frames.Running, "paused economy subscription stopped");
    }
}
