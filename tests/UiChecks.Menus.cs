using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SonnyWave;

internal static partial class UiChecks
{
    static int menuSurfaces, menuRows, menuBranches, menuActions, menuProbes;

    static void CheckMenu(GlassMenu menu, string group, bool shortArea = false)
    {
        if (shortArea) menu.Resources["MenuExtent"] = 216d;
        void Visit(ItemsControl parent, FrameworkElement root, string path)
        {
            menuSurfaces++;
            root.ApplyTemplate();
            root.Measure(new Size(420, 920));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            Require(PresentationSource.FromVisual(root) == null && root.ActualWidth > 180 &&
                root.ActualWidth < 420 && root.ActualHeight >= 32 && root.ActualHeight < 920,
                "bad menu size " + path + " " + root.RenderSize);
            var scroll = QuietChecks.Walk<ScrollViewer>(root).First();
            var all = parent.Items.OfType<MenuItem>().ToArray();
            Require(all.Length > 0, path + " no menu actions");
            foreach (var item in all)
            {
                var label = (string)item.Header;
                string full = path + "/" + label;
                if (item.HasItems && item.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "载入曲目…")))
                {
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, item));
                    Require(!item.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "载入曲目…")), full + " not populated");
                }
                Require(AutomationProperties.GetName(item) == label && label.Length > 0, full + " label");
                Require(item is GlassMenu.Entry entry && entry.HasAction != item.HasItems && item.IsEnabled,
                    full + " needs a command or a nonempty submenu");
                Require(item.ActualHeight >= 31 && item.ActualWidth > 175, full + " undersized");
                if (scroll.ScrollableHeight > 0)
                {
                    double pos = item.TranslatePoint(new(), scroll).Y;
                    if (pos < 0 || pos + item.ActualHeight > scroll.ViewportHeight)
                    {
                        scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset + pos - 6, 0, scroll.ScrollableHeight));
                        root.UpdateLayout();
                    }
                }
                foreach (var (x, y) in new[] { (.02, .05), (.48, .5), (.963, .91) })
                {
                    var point = item.TranslatePoint(new(x * item.ActualWidth, y * item.ActualHeight), root);
                    var hit = VisualTreeHelper.HitTest(root, point)?.VisualHit;
                    Require(Inside(hit, item), $"{full} {x} {y} unreachable at {point} in {root.RenderSize} via {hit?.GetType().Name}");
                    menuProbes++;
                }
                menuRows++;
                Record(path, path.Contains("本地播放列表") && !item.HasItems ? "所选本地歌曲" : label);
                if (item.HasItems)
                {
                    menuBranches++;
                    var popup = (Popup)item.Template.FindName("PART_Popup", item);
                    Require(popup != null && !popup.IsOpen && popup.Child != null, full + " popup");
                    Visit(item, (FrameworkElement)popup!.Child!, full);
                }
                else menuActions++;
            }
        }
        Visit(menu, menu, group);
        Require(!menu.IsOpen && PresentationSource.FromVisual(menu) == null, "menu should stay detached");
    }
    static async Task LiveMenus(Widget w)
    {
        var s = w.F.Shelf;
        var p = w.P;
        var site = new QQPlaybackChecks.Site { HoldLogin = true };
        w.ConfigureQQ(site);
        var center = new Widget.SettingsCenter(w);
        var box = center.Win;
        static void Invoke(GlassMenu menu, string name)
        {
            var item = menu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, name));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        }
        try
        {
            center.Select(SettingsPage.Account);
            Dialog(box, "设置 · QQ 登录");
            Click(box, "登录 QQ 音乐");
            Dialog(box, "设置 · QQ 确认中");
            Click(box, "继续登录");
            Require(site.Hold != null && site.Logins == 1, "continue never starts a duplicate QQ sign-in");
            site.Hold!.SetResult(false);
            await WaitFor(box, () => Items<Button>(box).Any(b => Label(b) == "登录 QQ 音乐"), "cancel simulated login");
            site.HoldLogin = false;
            Click(box, "登录 QQ 音乐");
            Dialog(box, "设置 · QQ 已登录");
            Require(site.Signed && Find(box, "退出登录").IsEnabled, "successful account state");
            s.Select(); s.Open = true; s.Settle();
            var song = new Song("远方", "试音室", "清晨", "001AAAA0000001");
            var pending = p.PlayList([song], 0);
            Require(p.Busy, "simulated loading");
            var menu = w.BuildMainMenu(true, true);
            CheckMenu(menu, "托盘菜单");
            Invoke(menu, "取消加载");
            await pending;
            Require(!p.Busy && !p.Playing && p.CurrentCloud == song, "cancel via tray leaves current selection");
            await p.Toggle();
            Require(p.Playing && p.Muted && site.Muted, "retry uses isolated muted QQ source");
            CheckMenu(w.MainMenu(false), "右键菜单");
            w.OpenQueue();
            var track = w.TrackMenu(0)!;
            CheckMenu(track, "队列曲目");
            Invoke(track, "暂停");
            Require(!p.Playing && site.Paused, "pause from track menu");
            Invoke(w.MainMenu(false), "播放");
            Require(p.Playing && site.Muted, "resume from player menu");
            Invoke(w.BuildMainMenu(true, true), "暂停");
            Require(!p.Playing, "pause from tray menu");
        }
        finally
        {
            box.Close(); p.ClearQueue(); s.Select(); s.Open = false; s.Settle();
        }
        Console.WriteLine("OK simulated QQ sign-in, duplicate prevention, busy tray, cancel, retry, track and player transport");
    }

    static async Task Menus(Widget w)
    {
        var s = w.F.Shelf;
        var song = new Song("雨燕", "试音室", "晨间电台", "123", Cloud: true, Online: true);
        var mix = new MixList(MusicServices.Net, "481", "音乐", 3, [song, song with { Online = false, Id = "129" }, song with { Cloud = false }]);
        using var session = new MusicAccount(new RecommendationChecks.Session());
        Require(await session.Verify(CancellationToken.None), "simulate account label");
        var original = w.S.Desktop;
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            foreach (bool desktop in new[] { false, true })
                foreach (bool linked in new[] { false, true })
                {
                    w.S.Desktop = desktop;
                    w.F.Cd = desktop;
                    if (linked) w.P.WaitFor("等待 QQ 音乐", "联动"); else w.P.Independent();
                    w.P.Files = [];
                    foreach (bool tray in new[] { false, true })
                        CheckMenu(w.MainMenu(tray), tray ? "托盘菜单" : "右键菜单", shortArea: !desktop);
                }
            w.P.Independent();
            w.P.Files = Enumerable.Range(1, 67).Select(i => i == 5 ? new string('音', 78) + "_多语言_.wav" : $"歌曲_{i:00}.flac").ToList();
            CheckMenu(w.MainMenu(true), "本地菜单", true);
            w.P.Files = [];
            s.Select(0, mix);
            foreach (var mode in Enum.GetValues<SongSort>())
            {
                s.Sort = mode; s.Refilter();
                CheckMenu(w.BuildSortMenu(), "排序", true);
            }
            s.Select(0, mix);
            CheckMenu(w.TrackMenu(0)!, "曲目");
            CheckMenu(w.TrackMenu(1)!, "受限曲目");
            CheckMenu(w.TrackMenu(2)!, "缺少来源");
            s.Access.Set(session); CheckMenu(w.TrackMenu(1)!, "权限更新"); s.Access.Set(null);
            s.Select(5, mix); CheckMenu(w.TrackMenu(2)!, "刷新推荐");
            s.Select(0, new MixList(MusicServices.QQ, "550", "收藏", 1, [song with { Cloud = false }]));
            CheckMenu(w.TrackMenu(0)!, "匹配来源");
            var stale = w.BuildSortMenu().Items.OfType<MenuItem>().Single(i => Equals(i.Header, "歌手"));
            s.QueueItems = [song, song, song];
            s.Select(4);
            stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, stale));
            Require(s.Sort == SongSort.Original, "stale menu changed a different view");
            for (int row = 0; row < 3; row++) CheckMenu(w.TrackMenu(row)!, "队列曲目", true);
        }
        w.S.Desktop = original; w.F.Cd = false; w.F.Dark = false;
        s.Select(); s.QueueItems = [];
        await LiveMenus(w);
        Require(menuBranches > 0 && menuRows == menuActions + menuBranches, "menu census");
        Console.WriteLine($"OK {menuSurfaces} menu surfaces, {menuActions} bound commands, {menuBranches} submenus, {menuProbes} hit probes including long page groups");
    }
}
