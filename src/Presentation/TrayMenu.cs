using System.Windows.Controls;

namespace SonnyWave;

internal sealed partial class Widget
{
    internal ContextMenu ShowMenu(bool fromTray = false, bool keyboard = false)
    {
        var menu = MainMenu(fromTray);
        if (desktop == null && IsVisible) Activate();
        OpenMenu(menu, keyboard);
        return menu;
    }

    internal GlassMenu MainMenu(bool fromTray) => BuildMainMenu(fromTray, shown);

    internal GlassMenu BuildMainMenu(bool fromTray, bool visible)
    {
        var menu = NewMenu(LinkStatus, fromTray);
        MenuItem Item(string label, Action? act = null, string shortcut = "", string icon = "", bool mark = false)
            => menu.Add(menu, label, act, shortcut, mark, icon);
        void OnlyWhenVisible(Action work) { if (!shown && !test) Reveal(); work(); }
        void RefreshChoices() => preferences?.RefreshChoices();

        if (fromTray)
        {
            Item(visible ? "隐藏组件" : "显示组件", () => { if (shown) Conceal(); else Reveal(); }, visible && !Drawer.Open ? "Esc" : "", "\uE7F4");
            Item("显示在主屏", () => { Home(); Reveal(); Save(); }, icon: "\uE7F8");
            menu.Divide();
        }
        Item(P.Busy ? "取消加载" : P.Playing ? "暂停" : "播放", () => _ = P.Toggle(), "空格",
            P.Busy ? "\uE711" : P.Playing ? "\uE769" : "\uE768");
        int count = P.CloudQueue?.Count ?? (P.WaitingForRights ? 0 : P.Files.Count);
        string position = count == 0 ? "Q" : $"{P.QueuePosition + 1:N0} / {count:N0}     Q";
        Item("播放队列", () => OnlyWhenVisible(OpenQueue), position, "\uE8FD");
        bool showLibrary = fromTray && !visible && Drawer.Open && !Drawer.IsQueue;
        Item(!showLibrary && Drawer.Open && !Drawer.IsQueue ? "收起音乐库" : "我的音乐库", () =>
        {
            if (showLibrary && !test) Reveal();
            else OnlyWhenVisible(LibraryShortcut);
        }, "L", "\uE8F1");

        if (!P.Linked)
        {
            var order = Item("播放顺序", shortcut: new[] { "顺序", "随机", "单曲" }[options.Order], icon: "\uE8B1");
            menu.Add(order, "顺序播放", () => SetOrder(0), check: options.Order == 0, icon: "\uE8FD");
            menu.Add(order, "随机播放", () => SetOrder(1), check: options.Order == 1, icon: "\uE8B1");
            menu.Add(order, "单曲循环", () => SetOrder(2), check: options.Order == 2, icon: "\uE8ED");
        }
        Item("播放与音量…", () => ShowPreferences(playbackTab: true), icon: "\uE767");
        menu.Divide();

        Item(F.Cd ? "切换为黑胶" : "切换为 CD", () => { Switch(); RefreshChoices(); }, "M", "\uE958");
        Item(F.Dark ? "浅色毛玻璃" : "深色毛玻璃", () => { Theme(); RefreshChoices(); }, "T", "\uE790");
        var layouts = Item("组件形态", shortcut: "B", icon: "\uE8A7");
        foreach (var (label, layout) in new[] { ("完整播放器", PlayerLayout.Full), ("迷你播放器", PlayerLayout.Mini), ("纯唱片", PlayerLayout.Disc), ("悬停黑胶", PlayerLayout.HoverVinyl) })
            menu.Add(layouts, label, () => { SetLayout(layout); RefreshChoices(); }, check: S.Layout == layout);
        var sizes = Item("组件大小", shortcut: $"{S.Zoom:P0}", icon: "\uE8A3");
        foreach (double z in new[] { .55, .7, Settings.DefaultZoom, 1, 1.25, 1.5 })
            menu.Add(sizes, $"{z:P0}", () => { Zoom(z); RefreshChoices(); },
                z == Settings.DefaultZoom ? "默认" : "", Abs(S.Zoom - z) < .005);
        menu.Divide(sizes);
        menu.Add(sizes, "自定义大小…", () => ShowPreferences(selected: SettingsPage.Appearance), "Ctrl + 滚轮");
        var placement = Item("桌面与位置", shortcut: S.Desktop ? "已嵌入" : "悬浮", icon: "\uE7F8");
        menu.Add(placement, "嵌入桌面", () => Dispatcher.InvokeAsync(() => { SetDesktop(!S.Desktop); RefreshChoices(); }), check: S.Desktop);
        if (!S.Desktop) menu.Add(placement, "始终置顶", () => { Topmost = !Topmost; Save(); }, check: Topmost);
        menu.Add(placement, "锁定位置", () => { S.LockPosition = !S.LockPosition; Save(); RefreshChoices(); }, check: S.LockPosition);
        menu.Add(placement, "边缘吸附", () => { S.SnapEdges = !S.SnapEdges; Save(); RefreshChoices(); }, check: S.SnapEdges);
        if (!fromTray) menu.Add(placement, "显示在主屏", () => { Home(); Reveal(); Save(); });
        menu.Divide();

        var local = Item("本地音乐", shortcut: P.Files.Count == 0 ? "" : $"{P.Files.Count:N0} 首", icon: "\uE8B7");
        menu.Add(local, "打开音乐…", Pick, "O", icon: "\uE8E5");
        menu.Add(local, "播放文件夹…", Folder, icon: "\uE8B7");
        if (P.Files.Count == 0) menu.Add(local, "Sea Glass  ·  试听", () => _ = P.Open(0, true), icon: "\uE768");
        else LocalFilesMenu(menu, local);
        Item("导入歌单…", () => Dispatcher.InvokeAsync(() => ShowImport()), "Ctrl + V", "\uE898");
        Item("音乐账号与播放权限…", () => Dispatcher.InvokeAsync(() => ShowPreferences(selected: SettingsPage.Account)), icon: "\uE77B");
        var sessions = Item("播放器联动", icon: "\uE71B");
        menu.Add(sessions, "独立播放", () => SelectMode(false), check: !P.Linked);
        menu.Add(sessions, "网易云音乐", () => ConnectTo(MusicApp.NetEase), check: P.Linked && Connected == MusicApp.NetEase);
        menu.Add(sessions, "QQ 音乐", () => ConnectTo(MusicApp.QQ), check: P.Linked && Connected == MusicApp.QQ);
        menu.Divide(sessions);
        menu.Add(sessions, "连接选项…", () => ShowPreferences(selected: SettingsPage.Link), icon: "\uE713");
        // Other Windows sessions are optional. Opening a general menu never waits
        // on the system media broker and a late reply cannot replace a selection.
        bool requested = false;
        sessions.SubmenuOpened += async (_, e) =>
        {
            if (e.OriginalSource != sessions || requested || test) return;
            requested = true;
            try
            {
                var all = await P.Sessions().WaitAsync(TimeSpan.FromSeconds(4));
                if (closed || !menu.IsOpen || menu != activeMenu) return;
                bool divided = false;
                foreach (var session in all)
                {
                    var id = session.SourceAppUserModelId;
                    if (MediaButtons.IsThisPlayer(id) || MediaSourceInfo.Identify(id) != MusicApp.Other) continue;
                    if (!divided) { menu.Divide(sessions); divided = true; }
                    var name = Path.GetFileNameWithoutExtension(id);
                    menu.Add(sessions, string.IsNullOrWhiteSpace(name) ? "其他播放器" : name, () => Attach(session, true), check: P.SourceId == id);
                }
            }
            catch { requested = false; }
        };
        menu.Divide();
        AddStartupItem(menu);
        Item("设置…", () => Dispatcher.InvokeAsync(() => ShowPreferences()), "Ctrl + ,", "\uE713");
        if (!fromTray) Item("隐藏到托盘", Conceal, Drawer.Open ? "" : "Esc", "\uE921");
        Item("退出 Sonny wave", () => Dispatcher.InvokeAsync(Close), icon: "\uE7E8");
        return menu;
    }

    void LocalFilesMenu(GlassMenu menu, MenuItem local)
    {
        var files = P.Files;
        const int pageLength = 30;
        var list = menu.Add(local, "本地播放列表", shortcut: $"{files.Count:N0} 首");
        for (int first = 0; first < files.Count; first += pageLength)
        {
            int begin = first, end = Min(begin + pageLength, files.Count);
            var group = files.Count > pageLength ? menu.Add(list, $"{begin + 1} – {end}") : list;
            bool filled = false;
            void Fill()
            {
                if (filled) return;
                var loading = group.Items.OfType<MenuItem>().FirstOrDefault();
                if (files != P.Files || end > files.Count)
                {
                    if (loading != null) group.Items.Remove(loading);
                    menu.Add(group, "列表已更新，请重新打开", enabled: false);
                    filled = true;
                    return;
                }
                for (int j = begin; j < end; j++)
                {
                    int pos = j;
                    var path = files[pos];
                    menu.Add(group, Path.GetFileNameWithoutExtension(path), () =>
                    {
                        if (P.Files != files || (uint)pos >= P.Files.Count || P.Files[pos] != path)
                        { Hint("列表已更新，请重新选择"); return; }
                        _ = P.Open(pos, true);
                    }, check: P.Queue == null && !P.Linked && pos == P.Index);
                }
                if (loading != null) group.Items.Remove(loading);
                filled = true;
            }
            if (group == list) Fill();
            else
            {
                menu.Add(group, "载入曲目…", enabled: false);
                group.SubmenuOpened += (_, e) => { if (e.OriginalSource == group) Fill(); };
            }
        }
    }
}
