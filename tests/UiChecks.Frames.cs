using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static partial class UiChecks
{
    static BitmapSource Snapshot(Face face)
    {
        if (!face.VinylMode) return ExperienceChecks.Snapshot(face);
        var size = face.Dock.Bounds.Size;
        face.Measure(size); face.Arrange(new Rect(size)); face.InvalidateVisual(); face.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(face); image.Freeze();
        return image;
    }
    static bool Different(BitmapSource original, BitmapSource changed)
    {
        int width = original.PixelWidth;
        int[] a = new int[width * original.PixelHeight], b = new int[a.Length];
        original.CopyPixels(a, width * 4, 0);
        changed.CopyPixels(b, width * 4, 0);
        int delta = 0;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i] && ++delta >= 10) return true;
        return false;
    }
    static void ClearFeedback(Face f)
    {
        Array.Clear(f.Heat);
        f.Seeking = null; f.VolumeLife = 0; f.NoticeLife = 0;
        f.Down = f.Hover = UiKey.Outside;
    }
    static void PaintPress(Face f, int key)
    {
        f.Down = f.Hover = key;
        if (key == UiKey.Seek) f.Seeking = .58;
        if (key is UiKey.Gain or UiKey.Speaker) f.VolumeLife = 1;
        if (key < f.Heat.Length) f.Heat[key] = 1;
    }
    static void Feedback(Widget w)
    {
        var f = w.F;
        var s = f.Shelf;
        var saved = f.VolumeLevel;
        f.Motion.Angle = 0; f.Motion.Static(false, false, false, 0);
        var board = new DrawingVisual();
        int changed = 0;
        using (var dc = board.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(147, 193, 227), Color.FromRgb(26, 49, 83), 40), null, new Rect(0, 0, 1130, 667));
            foreach (var mode in Enum.GetValues<PlayerLayout>())
                foreach (bool dark in new[] { false, true })
                {
                    f.Layout = mode;
                    f.Cd = dark && !f.VinylMode;
                    f.Dark = dark; f.Motion.Snap(f.Cd, dark);
                    f.Controls = 1; f.VolumeLevel = new Level(.56, false);
                    f.Dock.Reset(s);
                    if (f.VinylMode)
                    {
                        f.Dock.Step(.4, true, false, true);
                        f.Dock.Fit(new Rect(0, -350, 1200, 940), s, 1);
                    }
                    foreach (int key in f.PlayerActions)
                    {
                        ClearFeedback(f);
                        var initial = Snapshot(f);
                        PaintPress(f, key);
                        if (key == UiKey.Gain) f.VolumeLevel = new Level(.74, false);
                        var clicked = Snapshot(f);
                        Require(Different(initial, clicked), $"no visual feedback {mode} {key}");
                        changed++;
                    }
                    ClearFeedback(f);
                    int active = mode switch
                    {
                        PlayerLayout.Full => dark ? UiKey.Speaker : UiKey.Seek,
                        PlayerLayout.Mini => UiKey.Seek,
                        PlayerLayout.Disc => UiKey.Play,
                        _ => dark ? UiKey.Queue : UiKey.Library
                    };
                    PaintPress(f, active);
                    var pose = Snapshot(f);
                    double x = dark ? 565 : 0;
                    Rect rect = mode switch
                    {
                        PlayerLayout.Full => new Rect(x + 9, 5, 547.2, 278.4),
                        PlayerLayout.Mini => new Rect(x + 3, 304, 350, 111),
                        PlayerLayout.Disc => new Rect(x + 366, 257, 192, 192),
                        _ => new Rect(x + 17, 448, 529, 529 * pose.Height / pose.Width)
                    };
                    dc.DrawImage(pose, rect);
                }
        }
        var bmp = new RenderTargetBitmap(1130, 667, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(board);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
        using (var stream = File.Create(Path.Combine(".check", "ui-actions.png"))) png.Save(stream);
        f.Dock.Reset(s); ClearFeedback(f);
        f.Layout = PlayerLayout.Full; f.Motion.Snap(false, false); f.Cd = false; f.Dark = false;
        f.VolumeLevel = saved;
        Console.WriteLine($"OK {changed} player feedback states produce visible pixels");
    }
}
