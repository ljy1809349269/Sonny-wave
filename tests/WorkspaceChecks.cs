using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Web.WebView2.Core;
using SonnyWave;

internal static class WorkspaceChecks
{
    static void Check(bool value, string test)
    {
        if (!value) throw new Exception(test);
        Console.WriteLine("OK " + test);
    }
    static IEnumerable<T> Nodes<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T node) yield return node;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Nodes<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    static void Click(Window win, string label)
    {
        win.UpdateLayout();
        var button = Nodes<Button>(win).Single(x => x.Content.ToString() == label);
        if (!button.IsEnabled) throw new Exception("disabled " + label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static async Task Shot(Window win, string name)
    {
        await Task.Delay(320);
        win.UpdateLayout();
        var image = new RenderTargetBitmap((int)win.ActualWidth, (int)win.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render((Visual)win.Content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(".check", name + ".png")); png.Save(file);
        var viewer = Nodes<ScrollViewer>(win).First();
        Check(viewer.ScrollableHeight == 0, name + " fits");
    }
    public static async Task Settings(Widget w)
    {
        Directory.CreateDirectory(".check");
        w.ShowPreferences();
        PanelWindow Current() => Application.Current.Windows.OfType<PanelWindow>().Single();
        var win = Current();
        Click(win, "外观与动效"); await Shot(win, "appearance");
        Click(win, "迷你"); Check(w.S.Layout == PlayerLayout.Mini && w.F.Layout == PlayerLayout.Mini, "choose compact view");
        Click(win, "纯唱片"); Click(win, "节能");
        Check(w.F.Layout == PlayerLayout.Disc && w.S.Motion == MotionQuality.Economy, "disc-only economy view");
        var slider = Nodes<Slider>(win).Last(); slider.Value = 68;
        Check(Math.Abs(w.F.OpacityPreference - .68) < .001, "glass opacity applied");
        Click(win, "跟随系统"); win = Current(); Check(w.S.FollowSystem && w.F.Dark == WindowsTheme.Dark, "system theme");
        Click(win, "深色"); win = Current(); Check(w.F.Dark && !w.S.FollowSystem, "explicit night palette");
        Click(win, "常规设置");
        foreach (var option in new[] { "锁定位置", "边缘吸附", "记住窗口位置" })
        {
            var toggle = Nodes<CheckBox>(win).Single(x => x.Content?.ToString() == option);
            toggle.IsChecked = !toggle.IsChecked; toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        Check(w.S.LockPosition && !w.S.SnapEdges && !w.S.RememberPosition, "desktop preferences changed in isolated profile");
        Click(win, "播放器联动");
        win.UpdateLayout();
        Check(Nodes<TextBlock>(win).Any(t => t.Text.Contains("开启 SMTC")), "NetEase media-session setup path shown");
        var handoff = Nodes<CheckBox>(win).Single(x => x.Content?.ToString() == "切回独立播放时暂停原应用");
        handoff.IsChecked = true; handoff.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(w.S.PauseLinkedOnReturn && w.P.PauseOnReturn, "explicit app pause opt-in");
        Click(win, "音乐库"); await Shot(win, "library-settings");
        Click(win, "账号管理"); await Shot(win, "account-settings");
        Click(win, "关于"); await Shot(win, "about");
        Click(win, "查看引导"); win = Current(); await Shot(win, "welcome");
        Click(win, "CD"); Click(win, "悬浮"); Click(win, "开始使用");
        Check(w.S.Guided && w.F.Cd && !w.S.Desktop && !w.P.Playing, "welcome choices and paused startup");
    }

    public static async Task Modes(Widget w)
    {
        Directory.CreateDirectory(".check");
        static MediaSourceInfo App(string id, bool playing) => new(id, MediaSourceInfo.Identify(id), playing);
        var browser = App("msedge.exe", true);
        var net = App(@"D:\CloudMusic\cloudmusic.exe", false);
        var qq = App("QQMusic.EXE", true);
        Check(net.App == MusicApp.NetEase && qq.App == MusicApp.QQ && browser.App == MusicApp.Other, "desktop app IDs");
        Check(MediaSourceInfo.Pick([browser, qq, net], MusicApp.NetEase, true, null) == net, "locked ignores other active players");
        Check(MediaSourceInfo.Pick([browser, qq], MusicApp.NetEase, true, net.Id) == null, "wait for locked player");
        Check(MediaSourceInfo.Pick([browser, net, qq], MusicApp.NetEase, false, net.Id) == qq, "follow playing music, ignore browser");
        Check(MediaSourceInfo.Pick([browser], MusicApp.QQ, false, null) == null, "ignore unrelated sessions");
        Check(MediaSourceInfo.Pick([net with { Playing = true }, qq], MusicApp.NetEase, false, qq.Id) == qq, "avoid switching two active players");
        Check(AppMixer.Owner("QQMusic") == MusicApp.QQ && AppMixer.Owner("cloudmusic") == MusicApp.NetEase && AppMixer.Owner("chrome") == MusicApp.Other, "volume process allowlist");
        w.StartWidget();
        await w.P.Open(0, false, 12);
        w.F.VolumeLife = 0;
        Check(w.Hit(w.F.Speaker) == 6 && w.Hit(w.F.LibraryButton) == 5, "vinyl speaker separate from library");
        w.ChangeLevel(.31);
        Check(w.Hit(new Point(w.F.GainStart + 10, w.F.Speaker.Y)) == 7, "inline volume target");
        w.ShowPreferences(playbackTab: true);
        var window = Application.Current.Windows.OfType<PanelWindow>().Single();
        await Shot(window, "playback");
        Click(window, "静音");
        Check(w.P.Muted && Math.Abs(w.P.Volume - .31) < .001, "mute remembers gain");
        Click(window, "取消静音");
        Nodes<Slider>(window).Single().Value = 47;
        Check(!w.P.Muted && Math.Abs(w.P.Volume - .47) < .001, "settings slider");
        w.S.AutoConnect = false;
        Click(window, "客户端联动");
        Check(w.P.Linked && !w.P.Playing && w.CurrentLevel == null && w.P.Duration == 0, "waiting has no independent transport or volume");
        await w.P.Toggle();
        Check(!w.P.Playing, "waiting does not start local music");
        w.ConfigureLink(true, true);
        await Task.Delay(400);
        Click(window, "播放器联动");
        await Shot(window, "link");
        Click(window, "独立播放");
        Check(!w.P.Linked && Math.Abs(w.P.Seconds - 12) < .1 && Math.Abs(w.P.Volume - .47) < .001, "return preserves independent position, gain");
        w.F.Motion.Snap(true, true); w.F.Cd = true; w.F.Dark = true;
        Check(w.Hit(w.F.Speaker) == 6 && w.Hit(w.F.LibraryButton) == 5, "CD speaker separate from library");
        window.Close();
        foreach (var s in await w.P.Sessions())
        {
            var app = MediaSourceInfo.Identify(s.SourceAppUserModelId);
            if (app == MusicApp.Other) continue;
            w.ConnectTo(app);
            await Task.Delay(1400);
            Check(w.P.Remote != null && w.Connected == app, "live Windows link " + app);
            Console.WriteLine("Unique mixer session: " + (w.CurrentLevel != null));
            w.SelectMode(false);
        }
    }
    public static async Task Tools(Widget w)
    {
        Directory.CreateDirectory(".check");
        var links = PlaylistLinks.Inspect($"分享歌单 https://music.163.com/playlist?id={ImportChecks.NetPlaylistId}&uid=456 \nhttps://music.163.com/#/playlist?id={ImportChecks.NetPlaylistId} https://y.qq.com/n/ryqq/playlist/{ImportChecks.QQPlaylistId} https://music.163.com/song?id=25");
        Check(links.Count == 3 && links.Count(x => x.Error == null) == 2, "batch detects duplicate, cross-service links, song rejected");
        var lib = w.F.Shelf.Library;
        var a = new Song("a", "artist", "album", "1", Online: true, Cloud: true);
        var b = a with { Id = "2", Title = "b" };
        var list = lib.Put(new MixList(PlaylistLinks.Net, "65", "protected", 2, [a, b]));
        var partial = ImportReview.Compare(list with { Songs = [a] }, lib);
        Check(partial.Protected && partial.Removed == 1, "incomplete update preview");
        try { await w.CommitPlaylists([partial]); throw new Exception("partial update"); } catch (InvalidDataException) { }
        Check(lib.Lists.Single() == list, "incomplete update rejected");
        var duplicate = ImportReview.Compare(list with { Songs = [a, a, b], Total = 3 }, lib);
        Check(duplicate.Added == 1 && duplicate.Removed == 0, "preview differences include duplicate occurrences");
        int reads = 0;
        var view = new ImportViewModel((_, _, _) => Task.FromResult(++reads == 1 ? partial : duplicate));
        view.Inspect("https://music.163.com/playlist?id=65");
        await view.Read(view.Links[0], default, null);
        Check(view.CanRetry, "partial result can retry");
        await view.Read(view.Links[0], default, null); await view.Read(view.Links[0], default, null);
        Check(reads == 2 && !view.CanRetry && new ImportProgress(3564, 13, 52).Percent == 25, "complete result reused and progress is numeric");
        lib.Lists.Clear();
        foreach (int tab in new[] { 1, 2, 3 })
        {
            var shelf = w.F.Shelf; shelf.Select(tab);
            Check(shelf.View == 5 * Shelf.Row, "five full rows tab " + tab);
        }
        w.F.Shelf.Select();
        w.StartWidget();
        w.ShowPreferences();
        PanelWindow Current() => Application.Current.Windows.OfType<PanelWindow>().Single();
        var win = Current();
        await Shot(win, "settings");
        var covers = MusicSources.Shared.NetEase.Covers;
        await covers.Load(new Uri("https://test.invalid/cover"), _ => File.ReadAllBytesAsync("assets/SeaGlass.png"), default);
        Click(win, "存储与缓存");
        await Shot(win, "storage");
        Click(win, "清理缓存");
        Check(covers.Bytes > 0, "cache clear asks for confirmation first");
        Click(win, "确认清理");
        await Task.Delay(600);
        Check(covers.Bytes == 0 && lib.Lists.Count == 0, "clear memory covers without disturbing library");
        Click(win, "64 MB");
        Check(w.S.CacheThresholdMB == 64, "set cache threshold");
        Click(win, "播放与音量"); Click(win, "随机");
        Check(w.P.Shuffle && !w.P.Repeat, "switch playback mode");
        Click(win, "外观与动效"); Click(win, "深色"); win = Current();
        Check(w.F.Dark, "theme rebuilt without closing settings");
        win.Close();
        w.ShowImport();
        win = Current();
        await Task.Delay(160);
        var box = Nodes<TextBox>(win).Single();
        box.Text = $"https://music.163.com/#/playlist?id={ImportChecks.NetPlaylistId}\nhttps://y.qq.com/n/ryqq/playlist/{ImportChecks.QQPlaylistId}";
        await Shot(win, "import");
        Click(win, "预览歌单");
        Click(win, "取消读取");
        await Task.Delay(350);
        Check(lib.Lists.Count == 0 && box.IsVisible, "cancel leaves library unchanged");
        Click(win, "预览歌单");
        for (int i = 0; i < 180; i++)
        {
            await Task.Delay(200);
            if (Nodes<Button>(win).Any(x => x.Content.ToString() == "修改链接")) break;
        }
        await Shot(win, "review");
        Check(lib.Lists.Count == 0, "preview does not commit");
        Click(win, "导入所选  (2)");
        Check(lib.Lists.Count == 2 && w.F.Shelf.List?.Service == PlaylistLinks.Net, "batch commit / first result");
        var shelfNow = w.F.Shelf;
        shelfNow.Target = shelfNow.Scroll = 12 * Shelf.Row;
        var song = shelfNow.Tracks[12];
        var source = shelfNow.List!;
        var shortened = source with { Songs = source.Songs.Skip(1).ToList(), Total = source.Total - 1 };
        await w.CommitPlaylists([ImportReview.Compare(shortened, lib)]);
        Check(shelfNow.Tracks[(int)(shelfNow.Scroll / Shelf.Row)].Id == song.Id && lib.Lists.Count == 2, "update keeps scroll anchor and replaces list once");
    }

    public static async Task Cache(Widget w)
    {
        var root = Path.GetFullPath(Path.Combine(".check", "storage-" + Guid.NewGuid().ToString("N")));
        if (Directory.Exists(root)) throw new Exception("fixture already exists");
        Directory.CreateDirectory(root);
        var store = new AppStorage(root);
        var sentinel = Path.Combine(root, "library.json");
        File.WriteAllText(sentinel, "fixture");
        var env = await CoreWebView2Environment.CreateAsync(null, store.Web);
        var options = env.CreateCoreWebView2ControllerOptions();
        options.ProfileName = "SonnyMusic";
        var controller = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(w).EnsureHandle(), options);
        try
        {
            controller.IsVisible = false;
            var web = controller.CoreWebView2;
            web.IsMuted = true;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationCompleted += (_, e) => done.TrySetResult(e.IsSuccess);
            web.Navigate("https://music.163.com/");
            Check(await done.Task.WaitAsync(TimeSpan.FromSeconds(30)), "test-only WebView2 profile");
            await web.ExecuteScriptAsync("localStorage.setItem('sw-fixture','preserve')");
            await Task.Delay(2500);
            var before = store.Measure();
            Check(before.Library == 7 && before.Cache > 0 && !before.ShouldClean(0) && (before with { Cache = 67108864 }).ShouldClean(64), "measure disk and auto clean threshold");
            await store.ClearWebCache(w);
            await Task.Delay(1400);
            var after = store.Measure();
            Console.WriteLine($"Cache {before.Cache} + {before.Script} => {after.Cache} + {after.Script}");
            Check(after.Cache + after.Script < before.Cache + before.Script, "actual web cache decrease");
            Check(await web.ExecuteScriptAsync("localStorage.getItem('sw-fixture')") == "\"preserve\"" && File.ReadAllText(sentinel) == "fixture", "site storage and library untouched");
        }
        finally { controller.Close(); }
    }
}
