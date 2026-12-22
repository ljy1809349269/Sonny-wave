using System.Windows.Controls;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    sealed partial class SettingsCenter
    {
        StackPanel Modes(SettingsPage returnPage) => Choice(["独立播放", "客户端联动"], P.Linked ? 1 : 0, i =>
        {
            if (P.Linked != (i == 1)) w.SelectMode(i == 1);
            Select(returnPage);
        });

        internal void RefreshPlayback() { if (alive && Current == SettingsPage.Playback) Select(SettingsPage.Playback); }

        void Playback()
        {
            var modes = Modes(SettingsPage.Playback);
            var order = Choice(["顺序", "随机", "单曲"], w.options.Order, w.SetOrder);
            foreach (Button option in order.Children)
                Available(option, !P.Linked, "联动中请在原播放器调整播放顺序");
            var title = Win.Label("", 15, true);
            var origin = Win.Label("", 13, false, true);
            var slider = Slider("音量", 0, 100, 0, 1);
            slider.Width = double.NaN;
            slider.Margin = new Thickness(0, 0, 15, 0);
            var mute = Win.Button("静音", () => w.ChangeLevel(mute: true, show: false));
            mute.MinWidth = 86;
            var note = Win.Label("", 12, false, true);
            note.Margin = new Thickness(0, 10, 0, 0);
            bool changing = false, linked = P.Linked;
            slider.ValueChanged += (_, _) => { if (!changing) w.ChangeLevel(slider.Value / 100, show: false); };
            void Live()
            {
                if (!alive || Current != SettingsPage.Playback) return;
                if (linked != P.Linked) { Select(SettingsPage.Playback); return; }
                var level = w.CurrentLevel;
                origin.Text = P.SourceLabel;
                title.Text = (P.Linked ? "应用音量" : "独立音量") + (level == null ? "   ·   暂不可用" : $"    {level.Value.Value:P0}");
                mute.Content = level?.Muted == true ? "取消静音" : "静音";
                var unavailable = P.Remote == null ? "请先连接播放器" : "请在原播放器调节音量";
                foreach (Control item in new Control[] { mute, slider })
                    if (item.IsEnabled != (level != null)) Available(item, level != null, unavailable);
                changing = true;
                if (!slider.IsMouseCaptureWithin) slider.Value = (level?.Value ?? 0) * 100;
                changing = false;
                note.Text = !P.Linked ? "悬停扬声器可拖动音量，单击静音。滚轮或 ↑ ↓ 每次调整 4%。" :
                    P.Remote == null || P.Disconnected ? w.ConnectionHint :
                    level == null ? "请播放后再试。若仍无法确定音频通道，请在原应用调节。" :
                    "只调节对应应用在 Windows 混音器中的音量。";
            }
            var line = Line(slider, mute);
            line.Margin = new Thickness(0, 11, 0, 0);
            Page(Row("播放方式", P.Linked ? "由客户端输出声音" : "本地文件和导入的歌单", modes),
                Row("播放顺序", P.Linked ? "由客户端控制" : "适用于独立播放队列", order),
                Win.Card(Column(Line(title, origin), line, note), 15),
                Row("播放队列", "调整顺序不会改动原歌单", Win.Button("打开队列", () => { Win.Close(); w.OpenQueue(); w.Reveal(); })),
                Row("客户端连接", "管理网易云音乐与 QQ 音乐", Win.Button("连接选项", () => Select(SettingsPage.Link))));
            w.LinkUI = Live;
            Live();
        }

        void Link()
        {
            var apps = Choice(["网易云音乐", "QQ 音乐"], w.Target == MusicApp.QQ ? 1 : 0, i =>
            {
                w.ConnectTo(i == 1 ? MusicApp.QQ : MusicApp.NetEase); Select(SettingsPage.Link);
            }, repeat: true);
            var status = Win.Label(w.LinkStatus, 14, true);
            var help = Win.Label(w.ConnectionHint, 12, false, true);
            help.Margin = new Thickness(0, 4, 8, 0);
            var connect = Win.Button("立即连接", () => { w.ConnectTo(w.Target); Select(SettingsPage.Link); });
            bool linked = P.Linked;
            var target = w.Target;
            Page(Row("播放方式", "切换时保留独立队列和进度", Modes(SettingsPage.Link)),
                Row("首选播放器", "选择应用后会尝试连接", apps),
                Toggle("自动连接与重连", "只自动跟随音乐应用，忽略浏览器", S.AutoConnect, b => w.ConfigureLink(b, S.LockPlayer)),
                Toggle("锁定播放器", "断开后仅等待所选应用返回", S.LockPlayer, b => { w.ConfigureLink(S.AutoConnect, b); Select(SettingsPage.Link); }),
                Toggle("切回独立播放时暂停原应用", "仅对已连接且支持暂停的音乐客户端生效", S.PauseLinkedOnReturn,
                    b => P.PauseOnReturn = S.PauseLinkedOnReturn = b),
                Win.Card(Line(Column(status, help), connect), 12));
            w.LinkUI = () =>
            {
                if (!alive || Current != SettingsPage.Link) return;
                if (P.Linked != linked || target != w.Target) { Select(SettingsPage.Link); return; }
                status.Text = w.LinkStatus;
                help.Text = w.ConnectionHint;
            };
        }

        void Library()
        {
            var library = w.Drawer.Library;
            var open = Win.Button("打开音乐库", () => { Win.Close(); w.Drawer.Select(); if (!w.Drawer.Open) w.ToggleLibrary(); w.Reveal(); });
            var add = Win.Button("导入歌单", () => { Win.Close(); w.ShowImport(); }, true);
            var note = Win.Label(w.SyncMessage.Length == 0 ? "含删除或返回不完整的更新，需在对应歌单手动预览。" : w.SyncMessage, 13, false, true);
            var sync = Win.Button("同步歌单", () => _ = w.SyncLists(true));
            var folder = Win.Button("匹配文件夹", () => { Win.Close(); _ = w.MatchFolder(); });
            void RefreshSync()
            {
                Available(folder, !w.libraryReadOnly && !w.Drawer.Busy, w.libraryReadOnly ? "音乐库当前为只读" : "正在匹配，请等待本次扫描完成");
                var reason = w.libraryReadOnly ? "音乐库当前为只读" : w.synchronizing != null ? "正在检查歌单更新" :
                    library.Lists.Count == 0 ? "请先导入歌单" : "";
                Available(sync, reason.Length == 0, reason);
                note.Text = w.SyncMessage.Length > 0 ? w.SyncMessage : reason.Length > 0 ? reason :
                    "含删除或返回不完整的更新，需在对应歌单手动预览。";
            }
            RefreshSync();
            w.SyncUI = RefreshSync;
            var automatic = Toggle("自动同步公开歌单", "启用后立即检查旧歌单，之后每六小时检查一次", S.AutoSync, w.UpdateAutoSync);
            Available(automatic, !w.libraryReadOnly, "音乐库当前为只读");
            Available(add, !w.libraryReadOnly, "音乐库当前为只读");
            Page(Win.Card(Line(Win.Pair($"{library.Lists.Count} 份歌单  ·  {library.Lists.Sum(x => x.Songs.Count):N0} 首",
                    $"本地 {library.Local.Count:N0} 首    /    本机收藏 {library.Liked.Count:N0} 首"), Group(open, add))),
                automatic, Win.Card(Line(note, sync)),
                Row("本地音乐", "扫描文件夹并匹配已导入的曲目", folder),
                Win.Card(Win.Pair("五行音乐库", "登录后，网易云歌曲的红心与账号同步。原有收藏留在本机。F 搜索，J 定位，Q 打开队列。")));
        }

        void Account()
        {
            int revision = version;
            var identity = Win.Label(w.AccountSummary, 16, true);
            var detail = Win.Label(w.AccountDetail, 12, false, true);
            detail.Margin = new Thickness(0, 5, 8, 0);
            var avatar = new Border
            {
                Width = 47,
                Height = 47,
                CornerRadius = new CornerRadius(24),
                Margin = new Thickness(0, 0, 13, 0),
                Background = Win.Soft
            };
            var icon = Win.Label("\uE77B", 19);
            icon.FontFamily = new FontFamily("Segoe MDL2 Assets"); icon.HorizontalAlignment = HorizontalAlignment.Center;
            avatar.Child = icon;
            var head = new DockPanel();
            head.Children.Add(avatar); head.Children.Add(Column(identity, detail));
            var login = Win.Button(P.Access.SignedIn ? "管理账号" : "扫码登录", () => w.ShowAccount(), true);
            var verify = Win.Button("刷新权限", () => _ = w.RefreshAccount());
            var label = Win.Label("", 13, false, true);
            var qq = Win.Label("", 12, false, true);
            qq.Margin = new Thickness(0, 5, 8, 0);
            var qqButton = Win.Button("登录 QQ 音乐", () => _ = w.SignInQQ(), true);
            var qqExit = Win.Button("退出登录", () =>
                Confirm("退出 QQ 音乐", "仅清除此电脑上 Sonny wave 保存的 QQ 音乐登录，歌单和网易云登录会保留。", "退出登录", w.SignOutQQ));
            bool signedIn = P.Access.SignedIn;
            void Live()
            {
                if (!alive || version != revision) return;
                if (P.Access.SignedIn != signedIn) { Select(SettingsPage.Account); return; }
                identity.Text = w.AccountSummary.StartsWith("网易云音乐") ? w.AccountSummary : "网易云音乐  ·  " + w.AccountSummary;
                bool linkedQQ = w.qqPlayer?.SignedIn == true;
                qq.Text = w.qqMessage.Length > 0 ? w.qqMessage : w.qqPlayer?.SigningIn == true ? "请在官方登录窗口完成验证" :
                    linkedQQ ? "已登录  ·  播放权限由 QQ 音乐按歌曲确认" :
                    S.RememberQQ ? "已记住登录，点歌时自动确认" : "点歌时自动打开官方登录，支持 QQ 或微信";
                qqButton.Content = w.qqPlayer?.SigningIn == true ? "继续登录" : "登录 QQ 音乐";
                qqButton.Visibility = linkedQQ ? Visibility.Collapsed : Visibility.Visible;
                qqExit.Visibility = (linkedQQ || S.RememberQQ) && w.qqPlayer?.SigningIn != true ? Visibility.Visible : Visibility.Collapsed;
                Available(qqButton, !w.qqSigningOut, "正在退出 QQ 音乐");
                Available(qqExit, !w.qqSigningOut, "正在退出 QQ 音乐");
                detail.Text = w.AccountDetail;
                label.Text = S.RememberNetEase ? "网站会话由本机独立的 WebView2 配置保存" : "当前没有开启记住登录";
                Available(verify, signedIn && w.refresh == null, signedIn ? "正在刷新账号权限" : "请先登录网易云音乐");
            }
            var extra = Column(Toggle("显示头像和昵称", "仅在本机显示网易云账号信息", S.ShowAccountInfo, b => { S.ShowAccountInfo = b; Select(SettingsPage.Account); }),
                Win.Card(Line(label, verify)));
            extra.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            var qqIcon = Win.Label("\uE77B", 19);
            qqIcon.FontFamily = new FontFamily("Segoe MDL2 Assets"); qqIcon.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = new Border
            {
                Width = 47,
                Height = 47,
                CornerRadius = new CornerRadius(24),
                Background = Win.Soft,
                Margin = new Thickness(0, 0, 13, 0),
                Child = qqIcon
            };
            var qqHead = new DockPanel { Children = { badge, Column(Win.Label("QQ 音乐", 16, true), qq) } };
            Page(Win.Card(Line(head, login), 15),
                Win.Card(Line(qqHead, Group(qqButton, qqExit)), 15),
                extra,
                Win.Card(Win.Pair("点歌即播", "音乐库会按歌单自动选择平台。需要时登录一次，之后点歌即可。只播放平台允许的完整歌曲，已匹配的本地文件优先。")));
            w.AccountUI = Live; Live();
            if (signedIn && S.ShowAccountInfo && P.Access.Session is MusicAccount session) _ = Photo(session);
            async Task Photo(MusicAccount account)
            {
                try
                {
                    var image = await MusicSources.Shared.NetEase.Avatar(account.Avatar, w.lifetime.Token);
                    if (!alive || version != revision || image == null || account != P.Access.Session || !S.ShowAccountInfo) return;
                    avatar.Child = null; avatar.Background = Disc.Sleeve(image);
                }
                catch { }
            }
        }

        void About()
        {
            var badge = new Image { Width = 82, Height = 82, Source = BrandIcon.About, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(badge, BitmapScalingMode.HighQuality);
            var brand = Win.Label("Sonny wave", 24, true);
            var info = Win.Label("v" + ReleaseInfo.Version + "    /    Windows x64", 13, false, true);
            var intro = Column(brand, info);
            intro.VerticalAlignment = VerticalAlignment.Center;
            var status = Win.Label("只保存在本机，不含曲目、账号或指针位置。", 12, false, true);
            var stats = Win.Label(w.Diagnostics.Summary, 12, false, true);
            var details = Toggle("运行诊断", "仅在本次运行内统计开合、慢帧、资源和播放异常，关闭即清空。", S.DiagnosticsEnabled, value =>
            {
                w.ConfigureDiagnostics(value);
                stats.Text = w.Diagnostics.Summary;
            });
            var export = Win.Button("导出诊断", () =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = $"Sonny diagnostics {DateTime.Now:yyyy-MM-dd HH-mm-ss}.txt",
                    Filter = "诊断信息|*.txt",
                    AddExtension = true,
                    OverwritePrompt = false
                };
                if (dlg.ShowDialog(Win) != true) return;
                try { w.events.Export(dlg.FileName, w.Diagnostics); status.Text = "诊断文件已保存。"; }
                catch { status.Text = "未能保存，请选择未使用的文件名。"; }
            });
            Page(Win.Card(Line(intro, badge), 17),
                Row("本次更新", "同步网易云红心，改进悬停和断线恢复", Win.Button("版本与更新", () => BuildVersion().ShowDialog())),
                Row("使用引导", "重新了解唱片、音乐来源与桌面模式", Win.Button("查看引导", () => { Win.Close(); w.ShowGuide(); })),
                details,
                Win.Card(Line(Column(stats, status), export), 12),
                Win.Label("WPF  ·  NAudio  ·  TagLibSharp  ·  WebView2  ·  Windows SQLite", 12, false, true));
        }
    }
}
