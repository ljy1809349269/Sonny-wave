using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static class InteractionChecks
{
    static readonly List<string> failed = [];
    static void Expect(bool value, string feature)
    {
        Console.WriteLine((value ? "OK " : "FAIL ") + feature);
        if (!value) failed.Add(feature);
    }

    internal static void Render(FrameworkElement element, int width, int height, string? name = null)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.InvalidateVisual(); element.UpdateLayout();
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        if (name == null) return;
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(".check");
        using var stream = File.Create(Path.Combine(".check", name + ".png"));
        png.Save(stream);
    }

    static MenuItem Find(ItemsControl parent, string name) =>
        parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, name));

    static void Invoke(MenuItem item)
    {
        if (!item.IsEnabled) throw new InvalidOperationException("Disabled action " + item.Header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
    }

    static T? Child<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T found) return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (Child<T>(VisualTreeHelper.GetChild(parent, i)) is { } hit) return hit;
        return null;
    }
    static bool Hits(MenuItem item, GlassMenu menu, double x, double y)
    {
        var point = item.TranslatePoint(new Point(x * item.ActualWidth, y * item.ActualHeight), menu);
        DependencyObject? hit = VisualTreeHelper.HitTest(menu, point)?.VisualHit;
        while (hit != null && hit != item) hit = VisualTreeHelper.GetParent(hit);
        return hit == item;
    }
    static void SmallScreen(GlassMenu menu)
    {
        menu.Resources["MenuExtent"] = 285d;
        Render(menu, 278, 350);
        var scroll = Child<ScrollViewer>(menu)!;
        var bar = Child<ScrollBar>(scroll)!;
        var exit = Find(menu, "退出 Sonny wave");
        var thumb = Child<Thumb>(bar)!;
        Expect(scroll.ScrollableHeight > 280 && bar.ActualWidth == 11 &&
            thumb.ActualHeight is > 20 and < 180 && !Hits(exit, menu, .5, .5),
            "small taskbar display constrains tray menu to a themed scroll area");
        scroll.ScrollToBottom(); menu.UpdateLayout();
        Expect(Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset) < .1 &&
            Hits(exit, menu, .5, .5) && thumb.TranslatePoint(new Point(), bar).Y > 100 && !menu.IsOpen, "last tray action remains reachable on a short screen");
    }

    static void Preview(GlassMenu menu, string name)
    {
        menu.ApplyTemplate();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        int width = (int)Math.Ceiling(menu.DesiredSize.Width), height = (int)Math.Ceiling(menu.DesiredSize.Height);
        Expect(width is >= 220 and < 400 && height is >= 115 and < 900, $"{name} menu {width} x {height}");
        Render(menu, width, height, name);
        bool hitAll = true;
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
        {
            if (!Hits(item, menu, .5, .5) || !Hits(item, menu, .02, .02) || !Hits(item, menu, .96, .91) ||
                item.ActualHeight < 31 || !item.IsEnabled) hitAll = false;
        }
        Expect(hitAll && !menu.IsOpen && PresentationSource.FromVisual(menu) == null, name + " routes every visible row, no native popup");
    }

    static void InspectSubmenu(MenuItem branch, string? preview = null)
    {
        branch.ApplyTemplate();
        var popup = (Popup)branch.Template.FindName("PART_Popup", branch);
        if (popup.IsOpen || popup.Child is not FrameworkElement child) throw new Exception("missing flyout");
        child.Measure(new Size(420, 760));
        int width = (int)Math.Ceiling(child.DesiredSize.Width), height = (int)Math.Ceiling(child.DesiredSize.Height);
        if (width <= 180 || height <= 37) throw new Exception($"empty submenu {branch.Header}, {width}x{height}");
        Render(child, width, height, preview);
        foreach (MenuItem item in branch.Items.OfType<MenuItem>())
        {
            if (item.ActualHeight < 30 || !item.IsEnabled || item.Foreground is not SolidColorBrush)
                throw new Exception("unusable flyout row " + branch.Header + "/" + item.Header);
            if (item.HasItems) InspectSubmenu(item);
        }
    }
    static void Menus(Widget w)
    {
        var f = w.F;
        var s = f.Shelf;
        w.OpenQueue(); s.Settle();
        foreach (bool dark in new[] { false, true })
        {
            string tone = dark ? "-dark" : "-light";
            f.Dark = dark;
            var player = w.MainMenu(false);
            var tray = w.MainMenu(true);
            Preview(player, "menu-player" + tone);
            Preview(tray, "menu-tray" + tone);
            SmallScreen(w.MainMenu(true));
            foreach (var branch in player.Items.OfType<MenuItem>().Where(i => i.HasItems))
                InspectSubmenu(branch, (string)branch.Header == "播放顺序" ? "menu-order" + tone : null);
            Expect(player.Items.OfType<MenuItem>().Count(i => i.HasItems) == 6, "six fully populated submenus");
            s.Target = s.Scroll = 45 * Shelf.Row;
            Invoke(Find(player, "播放队列"));
            Expect(s.IsQueue && s.Target == 2 * Shelf.Row && s.KeyboardRow == 4, "queue menu entry locates the current item");
            Invoke(Find(tray, "我的音乐库"));
            Expect(s.Home && s.Open, "tray library returns from queue instead of hiding it");
            Invoke(Find(player, "播放队列"));
            Expect(Find(player, "播放队列").InputGestureText.Contains(3467.ToString("N0")) &&
                Find(tray, "播放队列").InputGestureText.Contains(3467.ToString("N0")) && Find(tray, "显示在主屏").IsEnabled &&
                Find(player, "本地音乐").Items.OfType<MenuItem>().All(item => item.Header?.ToString() != "本地播放列表"),
                "one active queue entry, no empty local submenu");
            Invoke(Find(Find(player, "播放顺序"), "顺序播放"));
            Expect(!w.P.Shuffle && !w.P.Repeat && !s.Shuffle, "order updates open queue");
            Invoke(Find(Find(tray, "播放顺序"), "随机播放"));
            Expect(w.P.Shuffle && s.Shuffle && !w.P.Repeat, "tray and queue share order");
            var track = w.TrackMenu(32)!;
            Preview(track, "menu-track" + tone);
            var count = s.Library.Liked.Count;
            Invoke(Find(track, "收藏"));
            Expect(s.Library.Liked.Count == count + 1, "favorite from song menu");
            Invoke(Find(w.TrackMenu(32)!, "取消收藏"));
            Expect(s.Library.Liked.Count == count, "unfavorite from song menu");
            s.Select(0, s.Library.Lists[0]);
            var sort = w.BuildSortMenu();
            Preview(sort, "menu-sort" + tone);
            Invoke(Find(sort, "歌名"));
            Expect(s.Sort == SongSort.Title && !s.Descending, "sort through menu command");
            Invoke(Find(w.BuildSortMenu(), "歌名"));
            Expect(s.Descending, "reverse sort through menu command");
            w.OpenQueue(); s.Settle();
        }
    }

    // Revisit the hit-test and command path while audio, the queue and the
    // SQLite writer are active. The fixture is always detached from the desktop.
    internal static async Task Endurance(Widget w, int cycle)
    {
        var f = w.F;
        var s = f.Shelf;
        if (w.IsVisible || new WindowInteropHelper(w).Handle != IntPtr.Zero) throw new Exception("visible test host");
        s.Open = true; s.Fit(0, 600);
        w.OpenQueue(); s.Settle();
        Render(f, 570, 750);
        var locate = new Point(462, s.Top + 94);
        if (VisualTreeHelper.HitTest(f, locate)?.VisualHit != f || w.Hit(locate) != 27)
            throw new Exception("queue input became unavailable");
        w.StartControl(w.Hit(locate), locate);
        await w.FinishControl(locate);
        if (s.KeyboardRow != w.P.QueuePosition || f.Down >= 0) throw new Exception("queue lost current position");
        var menu = w.MainMenu((cycle & 1) == 1);
        menu.Measure(new Size(410, 850));
        menu.Arrange(new Rect(menu.DesiredSize)); menu.UpdateLayout();
        var row = Find(menu, "播放队列");
        if (!row.IsEnabled || row.ActualHeight < 30 || menu.IsOpen || PresentationSource.FromVisual(menu) != null)
            throw new Exception("queue entry not available");
        s.Open = false; s.Settle();
    }

    static void Geometry(Widget w)
    {
        var f = w.F;
        var s = f.Shelf;
        int tested = 0;
        foreach (bool cd in new[] { false, true })
        foreach (bool up in new[] { false, true })
        foreach (double room in new[] { 244d, 470d })
        foreach (double zoom in new[] { .54, .8, 1, 1.55 })
        {
            s.Fit(up ? room : 0, up ? 0 : room);
            s.Target = 32 * Shelf.Row; s.Settle();
            f.Cd = cd; f.Motion.Snap(cd, false);
            int width = (int)Math.Round(570 * zoom);
            int height = (int)Math.Ceiling((290 + s.Scale * Shelf.Extra) * width / 570d);
            Render(f, width, height);
            var points = new (int X, int Y, int Key)[]
            {
                (54,35,11),(427,35,29),(514,33,10),(120,94,30),(282,94,31),(461,94,27),(498,147,164),
                (441,371,173),(92,371,172),(536,180,21),(78,206,166),(440,203,167)
            };
            foreach (var (x, y, key) in points)
            {
                var p = new Point((s.ShiftX + x * s.Scale) * width / 570,
                    (s.Offset + s.ShiftY + (s.Top + y) * s.Scale) * width / 570);
                if (!f.ContainsSurface(p) || VisualTreeHelper.HitTest(f, p)?.VisualHit != f || w.Hit(f.DesignPoint(p)) != key)
                    throw new Exception($"wrong hit cd={cd} up={up} scale={s.Scale} zoom={zoom} command={key}");
                tested++;
            }
            if (f.ContainsSurface(new Point(0, 0)) || VisualTreeHelper.HitTest(f, new Point(1, 1)) != null)
                throw new Exception("transparent area cannot steal a desktop click");
        }
        Expect(tested == 384, "384 native and WPF hit targets, 54 to 155 percent zoom, reduced drawer, both directions, transparent corners");
        s.Fit(0, 600); s.Settle();
    }

    static void Reversals(Widget w)
    {
        var f = w.F; var s = f.Shelf;
        int reachable = 0, hidden = 0;
        foreach (bool up in new[] { false, true })
        {
            s.Open = false; s.Settle();
            s.Fit(up ? 345 : 0, up ? 0 : 345);
            s.Open = true;
            const int width = 456;
            int height = (int)Math.Ceiling((290 + s.Scale * Shelf.Extra) * width / 570);
            f.Measure(new Size(width, height));
            f.Arrange(new Rect(0, 0, width, height));
            var surface = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            for (int i = 0; i < 64; i++)
            {
                if (i is 8 or 15 or 37 or 48) s.Open = !s.Open;
                s.Step(1d / 60);
                f.InvalidateVisual(); f.UpdateLayout();
                surface.Clear(); surface.Render(f);
                foreach (var (x, y, key) in new[] { (54, 34, 11), (282, 94, 31), (441, 371, 173), (498, 147, 164) })
                {
                    double designY = s.Top + s.Slide + y;
                    var p = new Point((s.ShiftX + s.Scale * x) * .8,
                        (s.Offset + s.ShiftY + s.Scale * designY) * .8);
                    var command = w.Hit(f.DesignPoint(p));
                    if (designY > s.Clip.Top && designY < s.Clip.Bottom)
                    {
                        if (command != key || VisualTreeHelper.HitTest(f, p)?.VisualHit != f)
                            throw new Exception($"lost visible control {key} during reversal {up}/{i}");
                        reachable++;
                    }
                    else
                    {
                        if (command == key || f.ContainsSurface(p))
                            throw new Exception($"clipped control {key} captured input {up}/{i}");
                        hidden++;
                    }
                }
            }
        }
        Expect(reachable + hidden == 512 && reachable > 0 && hidden > 0,
            $"128 reversal frames: {reachable} visible controls receive input, {hidden} clipped controls release it");
        s.Fit(0, 600); s.Open = true; s.Settle();
        Render(f, 570, 750);
    }

    static async Task Actions(Widget w)
    {
        var f = w.F;
        var s = f.Shelf;
        Point At(double x, double y) => new(x, s.Top + s.Slide + y);
        async Task Tap(Point p)
        {
            w.StartControl(w.Hit(p), p);
            await w.FinishControl(p);
            if (f.Down != -1) throw new Exception("stuck press");
        }
        s.Scroll = 32 * Shelf.Row + 4;
        s.Target = 61 * Shelf.Row;
        var heart = At(441, 147);
        w.StartControl(w.Hit(heart), heart);
        for (int i = 0; i < 5; i++) s.Step(1d / 60);
        await w.FinishControl(heart);
        Expect(s.Library.Liked.Single().Id == "33", "tap during scroll keeps the intended favorite");
        await Tap(heart);
        Expect(s.Library.Liked.Count == 0, "second tap unfavorites without playing");
        s.KeyboardRow = 33; s.Target = s.Scroll;
        for (int i = 0; i < 2; i++)
            await w.LibraryKeys(System.Windows.Input.Key.H, System.Windows.Input.ModifierKeys.Control);
        Expect(s.KeyboardRow == 33 && s.Library.Liked.Count == 0, "favorite shortcut follows the selected song");
        w.StartControl(w.Hit(heart), heart);
        s.Scroll += Shelf.Row; s.Target = s.Scroll;
        await w.FinishControl(heart);
        Expect(s.Library.Liked.Count == 0, "changed row cannot capture old press");
        w.StartControl(30, At(112, 93));
        w.CancelPress();
        await w.FinishControl(At(112, 93));
        Expect(!w.P.Shuffle && f.Down == -1, "capture loss cancels a pending action");
        await Tap(At(112, 93));
        Expect(w.P.Shuffle && s.Shuffle, "next pointer press succeeds");
        await Tap(At(282, 94));
        Expect(w.P.Repeat && s.Repeat && !s.Shuffle && !w.P.Shuffle &&
            Find(Find(w.MainMenu(false), "播放顺序"), "单曲循环").IsChecked, "repeat replaces shuffle in the queue and menu");
        await Tap(At(282, 94));
        Expect(!w.P.Repeat && !w.P.Shuffle && !s.Shuffle && !s.Repeat, "repeat toggles back to sequential order");
        await Tap(At(443, 95)); s.Settle();
        Expect(s.Target == 2 * Shelf.Row && s.KeyboardRow == 4, "locate marks the exact occurrence");
        await Tap(At(430, 34));
        Expect(s.Confirm && s.Count == 3467, "queue clearing requires confirmation");
        await Tap(At(54, 34));
        Expect(s.Home && !s.Confirm, "back cancels confirmation");
        await Tap(At(345, 422));
        Expect(s.IsQueue && s.Count == 3467 && s.KeyboardRow == w.P.QueuePosition, "library opens queue via footer with focus on current track");
        await Tap(At(515, 34));
        Expect(!s.Open, "collapse via the painted chevron");
        s.Settle();
        await Tap(f.LibraryButton);
        s.Settle();
        Expect(s.Open && s.IsQueue, "reopen via top player");
        s.Fit(0, 600); s.Settle();
        await Tap(At(429, 34)); await Tap(At(429, 34));
        Expect(s.Count == 0 && !s.Confirm && w.Hit(At(429, 34)) == 9 && s.Library.Lists[0].Songs.Count == 3467,
            "confirmed clear leaves playlist intact and hidden clear cannot be invoked");
        await Tap(At(448, 95));
        Expect(s.Home, "empty queue has a working return to library");
        await Tap(At(175, 177));
        Expect(s.List != null && !s.Home, "clicking playlist opens track view");
        var original = s.List;
        await Tap(At(54, 34));
        Expect(s.Home && original != null, "track view back arrow");
        var audio = Path.GetFullPath(Path.Combine(".check", "interaction-silent.wav"));
        if (!File.Exists(audio))
        {
            using var stream = new FileStream(audio, FileMode.CreateNew, FileAccess.Write);
            using var wav = new NAudio.Wave.WaveFileWriter(stream, new NAudio.Wave.WaveFormat(44100, 16, 1));
            wav.Write(new byte[88200 * 8], 0, 88200 * 8);
        }
        var smallList = s.Library.Lists[0].Songs.Take(10).Select(song => song with { File = audio }).ToList();
        w.P.RestoreQueue(smallList, 0, 0); w.OpenQueue(); s.Settle();
        await Tap(At(429, 34));
        w.AddToQueue(smallList[3], false);
        Expect(!s.Confirm && s.Count == 11, "a changed queue invalidates a pending clear confirmation");
        await Tap(At(499, 203));
        Expect(w.P.Playing && w.P.QueuePosition == 1 && w.P.Muted && w.P.Volume == 0, "row triangle plays the selected muted local item");
        await Tap(At(499, 203));
        Expect(!w.P.Playing && w.P.QueuePosition == 1, "current row toggles pause");
        await Tap(At(195, 259));
        Expect(w.P.Playing && w.P.QueuePosition == 2, "song title and play icon use the same action");
        await Tap(new Point(f.ButtonX(1), f.ButtonY));
        Expect(!w.P.Playing && !f.IsMouseCaptured, "center player pauses after multiple queue operations");
    }

    // Use design coordinates on the shown side, then map them through the same
    // transforms as the scaled, upward or downward drawer. No synthetic OS input.
    public static async Task Run(Widget w)
    {
        w.S.AutoConnect = false;
        w.P.SetMuted(true); w.P.SetVolume(0);
        var f = w.F; var s = f.Shelf;
        var songs = Enumerable.Range(1, 3467).Select(i => new Song("测试曲目 " + i, "Sonny wave", "Sea Glass", i.ToString(), "silent.wav")).ToList();
        s.Library.Lists.Add(new MixList(MusicServices.Net, "33", "测试歌单", songs.Count, songs));
        f.Cd = true; f.Motion.Snap(true, false);
        w.P.RestoreQueue(songs, 4, 0);
        w.OpenQueue();
        s.Fit(0, 600); s.Target = 32 * Shelf.Row; s.Settle();
        int Key(double x, double y) => w.Hit(new Point(x, s.Top + y + s.Slide));
        Render(f, 570, 750, "probe-controls");
        Expect(s.Count == 3467 && s.ActiveIndex == 4 && Key(498, 147) == 164 && Key(441, 371) == 173, "3467-row queue maps songs 33 through 37 and favorites");
        Expect(new[] { new Point(54, 316), new Point(426, 316), new Point(514, 316), new Point(114, 375),
            new Point(462, 375), new Point(441, 428), new Point(498, 652) }.All(p => VisualTreeHelper.HitTest(f, p)?.VisualHit == f),
            "WPF drawing receives clicks on title controls, pills, hearts and play icons");
        Expect(Key(54, 35) == 11 && Key(425, 35) == 29 && Key(514, 33) == 10 &&
            Key(120, 94) == 30 && Key(461, 94) == 27, "button centers use expected commands");
        Geometry(w);
        Reversals(w);
        await Actions(w);
        w.P.RestoreQueue(songs, 4, 0); w.OpenQueue(); s.Fit(0, 600); s.Target = 32 * Shelf.Row; s.Settle();
        w.SetOrder(0);
        s.Amount = .53;
        Expect(Key(120, 94) == 30 && Key(461, 94) == 27, "visible controls accept input during opening");
        s.Settle();
        s.Busy = true;
        await w.LibraryClick(Key(120, 94));
        Expect(w.P.Shuffle && s.Shuffle, "a background file index cannot disable queue controls");
        await w.LibraryClick(Key(461, 94));
        Expect(s.Target == 2 * Shelf.Row, "locate during indexing");
        await w.LibraryClick(Key(54, 35));
        Expect(s.Home, "navigation remains usable while indexing");
        s.Busy = false; s.Select();
        Expect(Key(127, 420) == 12, "quick import label is clickable");
        s.Select(0, s.Library.Lists[0]);
        Expect(Key(162.5, 94) == 19, "entire search field belongs to search");
        var unmatched = new Song("未匹配歌曲", "艺人", "", "fixture");
        s.Select(0, new MixList(MusicServices.QQ, "66", "QQ 音乐", 1, [unmatched]));
        Expect(Key(80, 420) == 13 && Key(214, 420) == 32 && Find(w.TrackMenu(0)!, "前往原平台 ↗").IsEnabled,
            "QQ matching and external link have separate actions, no navigation during tests");
        s.Filter = "未匹配"; s.Refilter();
        Expect(Key(80, 420) == 22 && Key(214, 420) == 9, "a filter hides the platform link and its target");
        s.Select(0, new MixList(MusicServices.Net, "66", "测试", 1, [unmatched]));
        Expect(Find(w.TrackMenu(0)!, "更新歌单…").IsEnabled, "legacy playlist points to update preview");
        s.Select();
        Menus(w);
        w.P.Files = Enumerable.Range(0, 65).Select(i => $"a_test_{i}.mp3").ToList();
        var folders = Find(Find(w.MainMenu(false), "本地音乐"), "本地播放列表");
        var segment = Find(folders, "31 – 60");
        segment.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, segment));
        Expect(segment.Items.Count == 30 && Find(segment, "a_test_30").IsEnabled &&
            Find(segment, "a_test_59").IsEnabled, "large local menu has actual playable rows with literal underscores");
        w.P.Files = [];
        Invoke(Find(segment, "a_test_30"));
        Expect(!w.P.Playing && f.Notice.Contains("已更新"), "stale menu cannot start a different local file");
        Expect(new WindowInteropHelper(w).Handle == IntPtr.Zero && !w.IsVisible, "no native test window");
        if (failed.Count > 0) throw new InvalidOperationException(string.Join(", ", failed));
    }
}
