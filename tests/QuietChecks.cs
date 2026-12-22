using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static class QuietChecks
{
    static void Check(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException(test);
        Console.WriteLine("OK " + test);
    }
    internal static IEnumerable<T> Walk<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var child in Walk<T>(VisualTreeHelper.GetChild(node, i))) yield return child;
    }

    // Render the same page controls entirely in memory. No Show, activation,
    // desktop embedding, media-session enumeration or system-wide input.
    internal static async Task Settings(Widget w)
    {
        Directory.CreateDirectory(".check");
        string[] names = ["settings", "appearance", "playback", "link", "library-settings",
            "account-settings", "storage", "about"];
        w.S.AutoConnect = false;
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            var panel = new Widget.SettingsCenter(w);
            var win = panel.Win;
            var content = (FrameworkElement)win.Content;
            try
            {
                for (int page = 0; page < names.Length; page++)
                {
                    if (page == 3)
                    {
                        // Set up a disconnected link, never starting a Windows session scan.
                        w.P.PauseOnReturn = false;
                        w.P.WaitFor("网易云音乐", "等待音乐播放");
                        w.S.AutoConnect = w.S.LockPlayer = true;
                    }
                    panel.Select(page);
                    var size = new Size(win.Width, win.Height);
                    void Layout()
                    {
                        content.Measure(size); content.Arrange(new Rect(size)); content.UpdateLayout();
                    }
                    Layout();
                    if (page == 6)
                        for (int i = 0; i < 60 && !Walk<Button>(content).Any(x => x.Content?.ToString() == "清理缓存"); i++)
                        { await Task.Delay(40); Layout(); }
                    var words = Walk<TextBlock>(content).Select(t => t.Text).ToArray();
                    if (page == 3) Check(words.Any(s => s.Contains("开启 SMTC")), "SMTC help is visible");
                    if (page == 6) Check(words.Any(s => s.Contains("预计可清理")), "storage estimate available");
                    if (page == 7) Check(words.Any(s => s.Contains(ReleaseInfo.Version) && s.Contains("Windows")), "about matches assembly");
                    Check(!win.IsVisible && new WindowInteropHelper(win).Handle == IntPtr.Zero &&
                        !w.IsVisible && w.DesktopHandle == IntPtr.Zero &&
                        Walk<ScrollViewer>(content).All(s => s.ScrollableHeight < .1) && words.Length >= 10,
                        names[page] + (dark ? " dark" : " light") + " measured without a native window");
                    int width = (int)Math.Ceiling(win.Width), height = (int)Math.Ceiling(win.Height);
                    var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(content);
                    var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
                    using var output = File.Create(Path.Combine(".check", "quiet-" + names[page] + (dark ? "-dark" : "") + ".png"));
                    png.Save(output);
                    if (page == 3)
                    {
                        Check(w.P.Linked && w.P.Remote == null && !w.P.Playing && words.Contains("等待播放器"),
                            "locked connection page renders in waiting state without an external app");
                        w.S.AutoConnect = w.S.LockPlayer = false;
                        w.P.Independent();
                    }
                }
            }
            finally { win.Close(); }
        }
    }

    internal static async Task Stream(Widget w)
    {
        var lib = new LibraryStore(AppStorage.Home).ReadOnly();
        var list = lib.Lists.Single(x => x.Service == MusicServices.Net && x.Total == 3564);
        var p = w.P;
        p.SetVolume(0);
        p.SetMuted(true);
        w.S.AutoConnect = w.S.Desktop = false;
        w.F.Shelf.Library = lib;
        Check(p.Cue(lib, null) && !p.Playing && p.Muted && p.CurrentCloud?.Online == true, "anonymous queue starts paused");
        await p.Toggle();
        await Task.Delay(650);
        var first = p.CurrentCloud;
        Check(p.Playing && p.Seconds > .15 && p.Duration > 30 && p.BufferedBytes > 0 && p.Bands!.Any(x => x > 0),
            "full-length public NetEase stream reaches muted decoder");
        for (int i = 0; p.Cover == null && i < 50; i++) await Task.Delay(100);
        Check(p.Cover != null && p.CloudQueue?.Count == list.Songs.Count(p.CanPlay), "artwork and playable queue");
        w.SelectMode(true);
        Check(p.Linked && p.Remote == null && !p.Playing, "park without connecting to another app");
        w.SelectMode(false);
        Check(!p.Linked && !p.Playing && p.CurrentCloud == first && p.Seconds > .15, "resume point preserved");
        await p.Seek(.42);
        Check(Math.Abs(p.Seconds / p.Duration - .42) < .03, "seek in memory");
        await p.Toggle(); await Task.Delay(350);
        Check(p.Playing && p.Seconds / p.Duration >= .42, "resume");
        await p.Skip(1);
        Check(p.Playing && p.CloudIndex == 1 && p.CurrentCloud != first && p.Muted, "second full track");
        var old = p.Skip(-1);
        await p.Open(0, false);
        await old;
        Check(!p.Playing && p.CloudQueue == null && p.Title == "Sea Glass" && p.Muted && p.Volume == 0 &&
            !w.IsVisible && w.DesktopHandle == IntPtr.Zero, "superseded cloud request, hidden throughout");
    }
}
