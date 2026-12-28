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
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SonnyWave;
using SonnyWave.Distribution;

internal static partial class UiChecks
{
    static readonly Dictionary<string, SortedSet<string>> inventory = new();
    static int checkedControls, disabledControls, dialogStates, dialogProbes;
    static readonly Rect SmallMonitor = new(-1160, -60, 720, 516);
    static readonly Rect NormalMonitor = new(0, 0, 1440, 920);
    static void Record(string screen, string label)
    {
        if (!inventory.TryGetValue(screen, out var list)) inventory[screen] = list = new(StringComparer.Ordinal);
        list.Add(label.Replace('\n', ' ').Replace('\r', ' ').Trim());
    }
    static bool Shown(DependencyObject item)
    {
        for (DependencyObject? n = item; n != null; n = VisualTreeHelper.GetParent(n))
            if (n is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }
    static bool CanExplain(Control item)
    {
        for (DependencyObject? n = item; n != null; n = VisualTreeHelper.GetParent(n))
            if (n is FrameworkElement { ToolTip: not null } c && ToolTipService.GetShowOnDisabled(c)) return true;
        return false;
    }
    static bool Inside(DependencyObject? target, DependencyObject item)
    {
        while (target != null && target != item) target = VisualTreeHelper.GetParent(target);
        return target != null;
    }
    static string Label(Control item)
    {
        var name = AutomationProperties.GetName(item);
        if (name.Length == 0 && item is ContentControl { Content: string value }) name = value;
        return name;
    }
    static void RevealControl(FrameworkElement root, FrameworkElement target)
    {
        for (DependencyObject? n = VisualTreeHelper.GetParent(target); n != null; n = VisualTreeHelper.GetParent(n))
        {
            if (n is not ScrollViewer viewer || viewer.ScrollableHeight <= 0) continue;
            double y = target.TranslatePoint(new(), viewer).Y;
            if (y >= 0 && y + target.ActualHeight <= viewer.ViewportHeight) continue;
            viewer.ScrollToVerticalOffset(Math.Clamp(viewer.VerticalOffset + y - 6, 0, viewer.ScrollableHeight));
            root.UpdateLayout();
        }
    }
    static void Inspect(FrameworkElement root, string page)
    {
        int total = 0;
        foreach (var c in QuietChecks.Walk<Control>(root).Where(x => x is Button or CheckBox or Slider or TextBox).Where(Shown))
        {
            RevealControl(root, c);
            var name = Label(c);
            var id = page + "/" + c.GetType().Name + " " + name;
            Require(!string.IsNullOrWhiteSpace(name), id + " has no accessible name");
            Require(c.ActualHeight >= 20 && c.ActualWidth >= 18 && double.IsFinite(c.ActualWidth), id + " too small " + c.RenderSize);
            Require(c.Focusable && c.IsTabStop, id + " unreachable via keyboard");
            if (!c.IsEnabled)
            {
                Require(c.Cursor != Cursors.Hand && CanExplain(c), id + " missing disabled reason");
                disabledControls++;
            }
            foreach (double x in c is CheckBox && c.ActualWidth > 200 ? new[] { .05, .5, .96 } : new[] { .14, .5, .86 })
            {
                var point = c.TranslatePoint(new(x * c.ActualWidth, .5 * c.ActualHeight), root);
                var hit = VisualTreeHelper.HitTest(root, point)?.VisualHit;
                Require(Inside(hit, c), $"{id} not reachable at {x} {point} in {root.RenderSize}, got {hit?.GetType().Name}");
                dialogProbes++;
            }
            if (c is Button) Require(c is GlassButton { HasAction: true }, id + " has no bound action");
            if (c is Button)
                foreach (var text in QuietChecks.Walk<TextBlock>(c))
                {
                    var box = text.TransformToAncestor(c).TransformBounds(new Rect(text.RenderSize));
                    Require(box.Left >= -1 && box.Right <= c.ActualWidth + 1 && box.Bottom <= c.ActualHeight + 1,
                        id + " button label clipped");
                }
            Record(page, page == "导入 · 批量核对" && c is CheckBox ? "选择或取消歌单" : name);
            total++; checkedControls++;
        }
        Require(total > 0, page + " missing visible actions");
        dialogStates++;
    }
    internal static void Dialog(PanelWindow win, string page, string? snapshot = null, bool small = false)
    {
        Require(!win.IsVisible && new WindowInteropHelper(win).Handle == IntPtr.Zero, page + " must be detached");
        var area = small ? SmallMonitor : NormalMonitor;
        win.Fit(area); win.PlaceAt(new(area.Left - 100, area.Bottom + 10));
        Require(area.Contains(new Rect(win.Left, win.Top, win.Width, win.Height)), page + " outside work area");
        Layout(win);
        var root = (FrameworkElement)win.Content;
        if (snapshot != null) InteractionChecks.Render(root, (int)Math.Ceiling(win.Width), (int)Math.Ceiling(win.Height), snapshot);
        Inspect(root, page);
    }
    static IEnumerable<T> Items<T>(PanelWindow w) where T : DependencyObject =>
        QuietChecks.Walk<T>((FrameworkElement)w.Content).Where(x => Shown(x));
    static Button Find(PanelWindow win, string name) =>
        Items<Button>(win).SingleOrDefault(b => Equals(b.Content, name)) ??
        throw new InvalidOperationException("missing action " + name);
    static void Click(PanelWindow win, string name)
    {
        var b = Find(win, name);
        Require(b.IsEnabled, name + " disabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));
    }
    static async Task WaitFor(PanelWindow win, Func<bool> ready, string reason)
    {
        for (int i = 0; i < 160; i++)
        {
            Layout(win);
            if (ready()) return;
            await Task.Delay(15);
        }
        throw new InvalidOperationException("dialog did not settle " + reason);
    }

    static async Task VersionActions(Widget.SettingsCenter center, bool dark)
    {
        var root = Path.GetFullPath(Path.Combine(".check","ui-update-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        string prior = typeof(Widget).Assembly.Location;
        string digest = VersionSlot.Hash(prior);
        VersionSlot.Apply(root,prior,"",digest);
        string current = Path.Combine(root,"fixture");
        File.WriteAllText(current,"current");
        string active = VersionSlot.Hash(current);
        VersionSlot.Apply(root,current,digest,active);
        string? choice = null;
        var panel = center.BuildVersion(false,root,()=>choice);
        try
        {
            Dialog(panel,"更新 · 可回退");
            Click(panel,"选择更新包");
            Require(Find(panel,"回退上一版").IsEnabled,"cancelled package selection");
            choice = Path.Combine(root,LocalUpdate.ZipName);
            Click(panel,"选择更新包");
            await WaitFor(panel,()=>Items<TextBlock>(panel).Any(t=>t.Text.StartsWith("无法校验更新")), "invalid package");
            Dialog(panel,"更新 · 无法校验",small:true);
            Click(panel,"回退上一版");
            await WaitFor(panel,()=>Items<Button>(panel).Any(x=>Equals(x.Content,"退出并回退")),"previous version");
            Dialog(panel,"更新 · 确认回退", "ui-rollback"+(dark ? "-dark" : ""));
            Dialog(panel,"更新 · 确认回退",small:true);
            Require(Items<TextBlock>(panel).Any(t=>t.Text==digest),"missing version checksum");
            Click(panel,"取消");
            Require(Find(panel,"回退上一版").IsEnabled && VersionSlot.Hash(Path.Combine(root,VersionSlot.Entry))==active &&
                VersionSlot.Previous(root,active)==digest,"cancelled rollback must preserve both versions");
            File.AppendAllText(Path.Combine(VersionSlot.Location(root,false),VersionSlot.OldFile),"damaged");
            Click(panel,"回退上一版");
            await WaitFor(panel,()=>Items<TextBlock>(panel).Any(t=>t.Text.StartsWith("上一版校验未通过")),"damaged previous");
            Dialog(panel,"更新 · 上一版损坏");
            Require(VersionSlot.Hash(Path.Combine(root,VersionSlot.Entry))==active,"corrupt history changed live version");
        }
        finally { panel.Close(); }
    }

    static async Task SettingsPages(Widget w)
    {
        using var session = new MusicAccount(new RecommendationChecks.Session());
        Require(await session.Verify(CancellationToken.None), "fixture verification");
        w.S.ShowAccountInfo = false;
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            var center = new Widget.SettingsCenter(w);
            var box = center.Win;
            try
            {
                center.Select(SettingsPage.General);
                Layout(box);
                var links = Items<Button>(box).Where(b => b.Tag is string).ToList();
                var pages = Enum.GetValues<SettingsPage>();
                Require(links.Count == pages.Length, "missing settings navigation");
                foreach (var page in pages)
                {
                    string nav = (string)links[(int)page].Content;
                    Click(box, nav);
                    if (page == SettingsPage.Storage)
                        await WaitFor(box, () => Items<Button>(box).Any(x => Equals(x.Content, "清理缓存")), "storage");
                    Require(center.Current == page && center.NextPage(true) == ((int)page + pages.Length - 1) % pages.Length &&
                        center.NextPage(false) == ((int)page + 1) % pages.Length, "settings cycle " + page);
                    foreach (bool small in new[] { false, true })
                        Dialog(box, "设置 · " + nav, small: small);
                }
                var locations = center.BuildCacheWindow(() => @"D:\Music\Sonny wave Cache");
                try
                {
                    Dialog(locations,"缓存目录 · 原位置");
                    Require(!Find(locations,"保存位置").IsEnabled, "unchanged cache path requires no write");
                    Click(locations,"选择文件夹");
                    Require(Find(locations,"保存位置").IsEnabled,"folder choice must enable save");
                    Dialog(locations,"缓存目录 · 选择", "cache-path" + (dark ? "-dark" : ""));
                    Dialog(locations,"缓存目录 · 小屏幕",small:true);
                    Click(locations,"恢复默认");
                    Require(!Find(locations,"保存位置").IsEnabled,"reset restores current path");
                }
                finally { locations.Close(); }
                foreach (bool managed in new[] { false,true })
                {
                    var version = center.BuildVersion(managed);
                    string caption = managed ? "安装版" : "免安装版";
                    Dialog(version, "版本与更新 · " + caption, managed ? null : "ui-version" + (dark ? "-dark" : ""));
                    Dialog(version, "版本与更新 · " + caption,small:true);
                    if (!managed) Require(!Find(version, "回退上一版").IsEnabled,"absent rollback must be explained");
                    Click(version,"第三方许可");
                    Dialog(version, "第三方许可");
                    var notices = Items<Button>(version).Where(b=>Equals(b.Content,"查看许可")).ToList();
                    Require(notices.Count==SonnyWave.Distribution.ReleaseNotes.Credits.Length, "missing bundled notices");
                    for (int notice=0;notice<notices.Count;notice++)
                    {
                        var item=Items<Button>(version).Where(b=>Equals(b.Content,"查看许可")).ElementAt(notice);
                        item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,item));
                        Dialog(version,"许可正文",small:true);
                        Click(version,"返回许可列表");
                        Layout(version);
                    }
                    Click(version,"返回"); Dialog(version,"返回版本管理");
                    version.Close();
                }
                await VersionActions(center,dark);
                w.F.Shelf.ReadOnly = true;
                foreach (var page in new[] { SettingsPage.General, SettingsPage.Library, SettingsPage.Storage })
                {
                    center.Select(page);
                    if (page == SettingsPage.Storage)
                        await WaitFor(box, () => Items<Button>(box).Any(x => Equals(x.Content, "导出备份")), "read only storage");
                    Dialog(box, "设置 · 只读");
                }
                w.F.Shelf.ReadOnly = false;
                center.Select(SettingsPage.Playback);
                Layout(box);
                Click(box, "连接选项");
                Require(center.Current == SettingsPage.Link, "connection options navigation");
                w.P.PauseOnReturn = false;
                w.P.WaitFor("QQ 音乐", "等待音乐播放");
                center.Select(SettingsPage.Playback);
                Dialog(box, "设置 · 联动等待");
                Require(Items<Slider>(box).Single().IsEnabled == false, "unavailable external volume");
                w.P.Independent();
                w.P.Access.Set(session);
                w.S.RememberQQ = true;
                center.Select(SettingsPage.Account);
                Dialog(box, "设置 · 登录后");
                Require(Find(box, "刷新权限").IsEnabled && Find(box, "退出登录").IsEnabled, "active platform controls");
                w.S.RememberQQ = false; w.P.Access.Set(null);
                center.Select(SettingsPage.Appearance);
                Layout(box);
                foreach (string option in new[] { "精致", "节能", "关闭", "精致", "CD", "黑胶", "迷你", "纯唱片", "悬停黑胶", "完整" })
                {
                    Click(box, option); Layout(box);
                    Require(AutomationProperties.GetItemStatus(Find(box, option)) == "已选择", "selection did not update " + option);
                }
                var size = Items<Slider>(box).Single(s => Label(s) == "组件大小");
                size.Value = 65; Click(box, "默认");
                Require(Math.Abs(w.S.Zoom - Settings.DefaultZoom) < .001, "default size");
                var opacity = Items<Slider>(box).Single(s => Label(s) == "玻璃不透明度");
                opacity.Value = 62;
                Require(Math.Abs(w.F.OpacityPreference - .62) < .001, "glass adjustment");
                opacity.Value = 100;
                var request = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int calls = 0;
                var confirm = center.BuildConfirmation("还原默认偏好", "保留歌单、收藏和队列。", "确认还原", () => { calls++; return request.Task; });
                Dialog(confirm, "确认窗口", "ui-confirm" + (dark ? "-dark" : ""));
                var submit = Find(confirm, "确认还原"); Click(confirm, "确认还原");
                submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, submit));
                Dialog(confirm, "确认处理中");
                Require(calls == 1 && !confirm.CloseButton.IsEnabled, "duplicate confirmation");
                request.SetException(new IOException());
                await WaitFor(confirm, () => Items<Button>(confirm).Any(b => Equals(b.Content, "关闭")), "operation failure");
                Dialog(confirm, "操作失败");
                Click(confirm, "关闭");
                var ok = center.BuildConfirmation("操作确认", "仅用于验证", "确认", () => { calls++; return Task.CompletedTask; });
                bool closed = false; ok.Closed += (_, _) => closed = true;
                Dialog(ok, "确认成功"); Click(ok, "确认");
                Require(closed && calls == 2, "one successful confirmation");
                var cancel = center.BuildConfirmation("操作确认", "仅用于验证", "确认", () => { calls++; return Task.CompletedTask; });
                Dialog(cancel, "取消确认"); Click(cancel, "取消");
                Require(calls == 2, "cancel has no effect");
            }
            finally { box.Close(); w.P.Access.Set(null); }
        }
        Console.WriteLine("OK eight settings pages and shortcuts, two displays, both themes, linked, signed in, choices, sliders and confirmation outcomes");
    }

    static async Task SearchAndGuide(Widget w)
    {
        var s = w.F.Shelf;
        s.Library.Local.AddRange(Enumerable.Range(1, 14).Select(i =>
            new Song($"雨燕 {i:00}", "小夜曲", "暮色", i.ToString(), "track" + i + ".wav")));
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            var tail = dark ? "-dark" : "";
            s.Select(1);
            s.Scroll = s.Target = 4 * s.RowHeight; s.KeyboardRow = 6;
            var search = w.BuildSearch();
            Dialog(search, "搜索音乐");
            var input = Items<TextBox>(search).Single();
            input.Text = "雨燕 02";
            await WaitFor(search, () => s.Count == 1, "search live results");
            Dialog(search, "搜索音乐", "ui-search" + tail);
            Click(search, "取消");
            Require(s.Filter == "" && s.Count == 14 && s.Scroll == 4 * s.RowHeight && s.Target == s.Scroll && s.KeyboardRow == 6,
                "dismiss search restores filters, scroll and selection");
            search = w.BuildSearch();
            Dialog(search, "搜索音乐", small: true);
            input = Items<TextBox>(search).Single(); input.Text = "no_match";
            await WaitFor(search, () => s.Count == 0, "empty search"); Dialog(search, "搜索无结果");
            Click(search, "清空");
            Require(input.Text == "" && !Find(search, "清空").IsEnabled, "clear search");
            input.Text = "雨燕 03"; Click(search, "完成");
            Require(s.Filter == "雨燕 03" && s.Count == 1 && s.Tracks[0].Id == "3", "accept before debounce");
            search = w.BuildSearch(); Dialog(search, "搜索音乐");
            Items<TextBox>(search).Single().Text = "新内容"; s.Select(2);
            Click(search, "×");
            Require(s.Tab == 2 && s.Filter == "", "stale search does not revert switched view");
            var guide = w.BuildGuide();
            Dialog(guide, "使用引导", "ui-guide" + tail);
            foreach (string option in new[] { "CD", "悬停黑胶", "黑胶", "导入歌单", "客户端联动", "本地歌曲", "悬浮", "嵌入桌面" })
            {
                Click(guide, option); Dialog(guide, "使用引导", small: true);
                Require(Find(guide, option).Foreground == Brushes.White, "guide choice " + option);
            }
            var before = (w.F.Cd, w.P.Linked, w.S.Desktop);
            Click(guide, "稍后设置");
            Require((w.F.Cd, w.P.Linked, w.S.Desktop) == before, "guide cancellation");
            guide = w.BuildGuide(); Dialog(guide, "使用引导");
            Click(guide, "开始使用");
            Require((w.F.Cd, w.P.Linked, w.S.Desktop) == before && w.F.NoticeLife > 0, "guide start with existing host");
        }
        s.Library = new MusicLibrary(); s.Select();
        w.F.NoticeLife = 0;
        Console.WriteLine("OK search no result, clear, cancel, immediate accept, changed view and onboarding selections");
    }

    static void Accounts()
    {
        int logouts = 0, reloads = 0;
        foreach (bool dark in new[] { false, true })
            foreach (string service in new[] { MusicServices.Net, MusicServices.QQ })
            {
                bool net = service == MusicServices.Net;
                var bar = new AccountToolbar(service, dark, false);
                bar.ConfirmedSignOut += () => logouts++;
                bar.ReloadRequested += () => reloads++;
                void Paint(string state, int width, bool capture = false)
                {
                    bar.Measure(new Size(width, double.PositiveInfinity));
                    int h = (int)Math.Ceiling(bar.DesiredSize.Height);
                    Require(h >= 55 && h <= 176, service + " toolbar height " + h);
                    var prefix = net ? "ui-account-netease" : "ui-account-qq";
                    InteractionChecks.Render(bar, width, h, capture ? prefix + (dark ? "-dark" : "") : null);
                    Inspect(bar, service + " · " + state);
                    Require(AutomationProperties.GetAutomationId(bar.Status) == "AccountStatus", "status announcement");
                    Require(bar.Status.ActualHeight > 0 && bar.Status.ActualWidth > 120 &&
                        bar.Status.TranslatePoint(new Point(0, bar.Status.ActualHeight), bar).Y <= h, "visible account message");
                }
                void Fire(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));
                bar.Status.Text = net ? "请使用网易云音乐手机应用扫码，验证后会自动返回。" : "用 QQ 或微信登录 QQ 音乐，完成后会自动返回。";
                Paint("登录", 860, !net); Paint("窄屏", 406);
                Require(bar.Remember.Template.FindName("knob", bar.Remember) is FrameworkElement,
                    "account remember switch should share settings styling");
                bar.Remember.IsChecked = true;
                Paint("记住登录", 406);
                bar.Remember.IsChecked = false;
                int count = reloads;
                Fire(bar.Reload); Require(reloads == count + 1, "reload");
                bar.ShowState(false, "核对登录", false);
                bar.Status.Text = "官网核对暂未完成，请确认手机上的登录请求。连接恢复后可再点一次核对登录，已导入的歌单不受影响。";
                Paint("重试等待", 404);
                Fire(bar.Reload); Require(reloads == count + 1, "disabled reload must not trigger");
                if (!net) continue;
                bar.ShowHeartReview(true);
                bar.Status.Text = "《未寄出的明信片》 · 可在下方点「收藏」并选「我喜欢的音乐」。";
                Paint("红心官网核对", 990); Paint("窄屏核对红心", 406);
                Require(bar.Logout.Visibility == Visibility.Collapsed && bar.Reload.IsEnabled &&
                    Equals(bar.Reload.Content,"核对并返回"),"heart review only returns to app");
                int beforeReview=reloads;
                Fire(bar.Reload); Require(reloads==beforeReview+1, "review button uses read-only return");
                bar.Status.Text = "已核对 3,564 首歌曲的播放权限";
                bar.ShowState(true, "刷新权限", true); Paint("已登录", 664, true);
                Require(bar.Remember.Visibility == Visibility.Collapsed, "signed-in remember hidden");
                int before = logouts;
                Fire(bar.Logout);
                Paint("确认退出", 404);
                Require(bar.Confirming && logouts == before, "first click only requests confirmation");
                Fire(bar.Cancel); Require(!bar.Confirming && logouts == before, "cancel exit");
                Fire(bar.Logout); bar.ResetConfirmation();
                Fire(bar.Logout);
                Require(logouts == before && bar.Confirming, "reopen never inherits confirmation");
                Fire(bar.Logout);
                Require(logouts == before + 1 && !bar.Confirming, "confirm exactly once");
            }
        Console.WriteLine("OK NetEase and QQ account bars, wrapping text, disabled retry and logout reset");
    }

    static async Task Imports(Widget w)
    {
        const string net = "https://music.163.com/playlist?id=12345", qq = "https://y.qq.com/n/ryqq/playlist/54321";
        var s = w.F.Shelf;
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            int reads = 0;
            Task<ImportReview> Read(string url, CancellationToken token, IProgress<ImportProgress>? progress)
            {
                reads++;
                if (reads == 2) return Task.FromException<ImportReview>(new System.Net.Http.HttpRequestException());
                string service = url.Contains("qq.com") ? MusicServices.QQ : MusicServices.Net;
                var song = new Song("雨燕", "试音室", "晨间电台", service == MusicServices.QQ ? "000ABC12345678" : "98", Cloud: service == MusicServices.Net);
                var list = new MixList(service, "12345", "秋日小径", 1, [song]);
                return Task.FromResult(ImportReview.Compare(list, s.Library));
            }
            s.Busy = true;
            var win = w.BuildImporter("", read: Read);
            Dialog(win, "导入 · 空白");
            Require(!Find(win, "添加本地文件夹").IsEnabled, "busy folder disabled");
            s.Busy = false; w.NotifyFolderState();
            Require(Find(win, "添加本地文件夹").IsEnabled, "folder action returns after scanning");
            var edit = Items<TextBox>(win).Single();
            edit.Text = "无法识别的文字"; Dialog(win, "导入 · 无效");
            edit.Text = net; Dialog(win, "导入 · 预览", small: true);
            w.ShowImport(qq);
            Dialog(win, "导入 · 追加");
            Require(edit.Text.Contains(net) && edit.Text.Contains(qq), "append in editing");
            Click(win, "预览歌单"); Dialog(win, "导入 · 部分失败");
            var first = Items<CheckBox>(win).Single(); first.IsChecked = false;
            Dialog(win, "导入 · 取消选择");
            Click(win, "重试未完成项"); Dialog(win, "导入 · 核对");
            Require(Items<CheckBox>(win).Select(x => x.IsChecked).SequenceEqual(new bool?[] { false, true }),
                "unchanged link selection survives retry");
            w.ShowImport(net);
            Dialog(win, "导入 · 回到编辑");
            Require(Items<TextBox>(win).Single().Text.Contains(qq), "review append keeps previous input");
            Click(win, "预览歌单"); Dialog(win, "导入 · 重新核对");
            Require(Items<CheckBox>(win).Count() == 2, "deduplicate incoming shares");
            Click(win, "修改链接"); Dialog(win, "导入 · 修改");
            Click(win, "×");
            win = w.BuildImporter(net, read: async (_, ct, _) =>
            {
                await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException();
            });
            Dialog(win, "导入 · 打开");
            Click(win, "预览歌单"); Dialog(win, "导入 · 读取中");
            w.ShowImport(qq);
            await WaitFor(win, () => Items<TextBox>(win).Any(b => b.Text.Contains(qq)), "incoming share during preview");
            Dialog(win, "导入 · 读取中追加");
            Require(s.Library.Lists.Count == 0, "preview never writes");
            Click(win, "预览歌单"); Dialog(win, "导入 · 取消");
            Click(win, "取消读取");
            await WaitFor(win, () => Items<TextBox>(win).Any(), "cancel read");
            Click(win, "×");
            win = w.BuildImporter(net, read: Read); Dialog(win, "导入 · 防重");
            Click(win, "预览歌单"); Dialog(win, "导入 · 确认");
            var save = Find(win, "导入所选  (1)");
            for (int i = 0; i < 2; i++) save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save));
            Require(s.Library.Lists.Count == 1, "double click single transient import");
            s.Library = new MusicLibrary(); s.Select(); s.Open = false; s.Fit(0, 600); s.Settle();
        }
        Console.WriteLine("OK empty, invalid, valid, busy, retry, deselect, edit, cancel, incoming share during preview, duplicate submit");
    }

    static void ImportVariations(Widget w)
    {
        const string album = "https://i.y.qq.com/n2/m/share/details/album.html?albumId=12345";
        const string link = "https://c6.y.qq.com/base/fcgi-bin/u?__=sample";
        var s = w.F.Shelf;
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            var songs = new List<Song> { new("晨光", "试音室", "月台", "001AAAA0000001"), new("秋日", "试音室", "月台", "002AAAA0000002") };
            var full = new MixList(MusicServices.QQ, MusicServices.AlbumPrefix + "12345", "月台", 2, songs);
            int tries = 0;
            Task<ImportReview> Read(string _, CancellationToken token, IProgress<ImportProgress>? progress)
            {
                tries++;
                if (tries == 1) return Task.FromException<ImportReview>(new System.Net.Http.HttpRequestException());
                var mix = tries is 2 or 4 ? full with { Songs = [songs[0]] } : full;
                return Task.FromResult(ImportReview.Compare(mix, s.Library));
            }
            var win = w.BuildImporter(link, read: Read);
            Dialog(win, "导入 · QQ 分享");
            Click(win, "预览链接"); Dialog(win, "导入 · 全部失败");
            Require(!Items<CheckBox>(win).Any(), "failed item is a message, never a selection");
            Click(win, "重新读取"); Dialog(win, "导入 · 曲目不全");
            Require(Items<CheckBox>(win).Single().IsChecked == false && !Items<Button>(win).Any(x => Label(x).StartsWith("导入 ")),
                "partial album never silently selected");
            Click(win, "重试未完成项"); Dialog(win, "导入 · 补全");
            Items<CheckBox>(win).Single().IsChecked = true;
            Dialog(win, "导入 · 选中专辑");
            Click(win, "导入 2 首");
            Require(s.Library.Lists.Single().Songs.Count == 2, "short link imports full album");
            win = w.BuildImporter(album, read: Read);
            Dialog(win, "导入 · QQ 专辑");
            Click(win, "预览专辑"); Dialog(win, "导入 · 保护原专辑");
            Require(!Items<CheckBox>(win).Any() && s.Library.Lists.Single().Songs.Count == 2,
                "incomplete refresh keeps original tracks");
            Click(win, "重新读取"); Dialog(win, "导入 · 更新专辑");
            Click(win, "确认更新");
            Require(s.Library.Lists.Single().Songs.Count == 2 && tries == 5, "replace without duplicate");
            s.Library = new MusicLibrary(); s.Select(); s.Open = false; s.Fit(0, 600); s.Settle();
        }
        Console.WriteLine("OK QQ short link, album, partial and retry, existing album protection, confirm update");
    }

    static void BatchImport(Widget w)
    {
        var s = w.F.Shelf;
        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            var seed = Enumerable.Range(1, 20).Select(i => "https://music.163.com/playlist?id=" + (85000 + i));
            int reads = 0;
            Task<ImportReview> Read(string url, CancellationToken token, IProgress<ImportProgress>? _)
            {
                string id = url.Split('=').Last();
                var track = new Song("晨光", "试音室", "月台", id, Cloud: true, Online: true);
                var mix = new MixList(MusicServices.Net, id, $"清晨散步  ·  {++reads:00}", 1, [track]);
                return Task.FromResult(ImportReview.Compare(mix, s.Library));
            }
            var win = w.BuildImporter(string.Join(Environment.NewLine, seed), read: Read);
            Dialog(win, "导入 · 批量粘贴", small: true);
            Click(win, "预览歌单");
            Dialog(win, "导入 · 批量核对", small: true);
            var toggles = Items<CheckBox>(win).ToArray();
            var list = Items<ScrollViewer>(win).Single(x => x.ScrollableHeight > 0);
            Require(toggles.Length == 20 && reads == 20 && list.VerticalOffset > 0,
                "every batch item including the twentieth must be reachable");
            var root = (FrameworkElement)win.Content;
            var scroll = QuietChecks.Walk<ScrollBar>(list).Single(x => Shown(x) && x.Orientation == Orientation.Vertical);
            var track = (Track)scroll.Template.FindName("PART_Track", scroll);
            Require(track.DecreaseRepeatButton.Command == ScrollBar.PageUpCommand &&
                track.IncreaseRepeatButton.Command == ScrollBar.PageDownCommand, "scrollbar page actions");
            var thumb = track.Thumb;
            var grip = thumb.TranslatePoint(new(thumb.ActualWidth / 2, thumb.ActualHeight / 2), root);
            Require(thumb.ActualHeight >= 8 && Inside(VisualTreeHelper.HitTest(root, grip)?.VisualHit, thumb),
                "long list scrollbar thumb is reachable");
            Record("导入 · 批量核对", "滚动滑块、上翻和下翻");
            void Toggle(CheckBox item)
            {
                var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(item);
                ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
                root.UpdateLayout();
            }
            Toggle(toggles[^1]);
            Require(Find(win, "导入所选  (19)").IsEnabled && toggles[^1].IsChecked == false, "deselect last");
            InteractionChecks.Render(root, (int)Math.Ceiling(win.Width), (int)Math.Ceiling(win.Height),
                dark ? "ui-batch-dark" : "ui-batch");
            Toggle(toggles[^1]);
            Require(Find(win, "导入所选  (20)").IsEnabled, "reselect last");
            RevealControl(root, toggles[0]); Toggle(toggles[0]);
            Require(list.VerticalOffset == 0, "first item remains reachable");
            Click(win, "导入所选  (19)");
            Require(s.Library.Lists.Count == 19 && s.Library.Lists.All(x => x.Id != "85001") &&
                s.Library.Lists.Last().Id == "85020", "batch commit matches the selected cards in order");
            s.Library = new MusicLibrary(); s.Select(); s.Open = false; s.Fit(0, 600); s.Settle();
        }
        Console.WriteLine("OK 20-link batches, actual scrollbar grip and page commands, toggles, order and selection");
    }

    static async Task Tools(Widget w)
    {
        await SettingsPages(w);
        await SearchAndGuide(w);
        Accounts();
        await Imports(w);
        ImportVariations(w);
        BatchImport(w);
        await Menus(w);
        Console.WriteLine($"OK {dialogStates} detached tool layouts, {checkedControls} controls including {disabledControls} disabled, {dialogProbes} hit probes");
        Require(!w.IsVisible && w.DesktopHandle == IntPtr.Zero && w.P.Muted && w.P.Volume == 0, "no interactive host or system audio");
    }
}
