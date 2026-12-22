using System.Windows.Controls;
using System.Windows.Input;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal enum SettingsPage { General, Appearance, Playback, Link, Library, Account, Storage, About }

internal sealed partial class Widget
{
    static readonly ControlTemplate LevelBar = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
            <Grid Height="26" Background="Transparent">
                <Border Height="5" Background="#507FA2BD" CornerRadius="3" Margin="6,0"/>
                <Track x:Name="PART_Track">
                    <Track.DecreaseRepeatButton>
                        <RepeatButton Focusable="False" Command="Slider.DecreaseLarge">
                            <RepeatButton.Template><ControlTemplate TargetType="RepeatButton">
                                <Border Height="5" CornerRadius="3" Margin="6,0,-7,0" Background="#F47734"/>
                            </ControlTemplate></RepeatButton.Template>
                        </RepeatButton>
                    </Track.DecreaseRepeatButton>
                    <Track.Thumb>
                        <Thumb Width="16" Height="16">
                            <Thumb.Template><ControlTemplate TargetType="Thumb">
                                <Ellipse Fill="#F47734" Stroke="White" StrokeThickness="2"/>
                            </ControlTemplate></Thumb.Template>
                        </Thumb>
                    </Track.Thumb>
                    <Track.IncreaseRepeatButton>
                        <RepeatButton Focusable="False" Command="Slider.IncreaseLarge">
                            <RepeatButton.Template><ControlTemplate TargetType="RepeatButton">
                                <Border Background="Transparent"/>
                            </ControlTemplate></RepeatButton.Template>
                        </RepeatButton>
                    </Track.IncreaseRepeatButton>
                </Track>
            </Grid>
            <ControlTemplate.Triggers>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".4"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    Task? backupJob;
    internal Task Backup(string destination)
    {
        if (settingsStore.ReadOnly || libraryReadOnly || backupJob is { IsCompleted: false })
            throw new InvalidOperationException();
        CaptureSettings();
        var preferences = SettingsStore.Export(S);
        var snapshot = writer?.Snapshot() ?? Task.FromResult(Drawer.Library.Copy());
        return backupJob = Task.Run(async () =>
        {
            var library = await snapshot.ConfigureAwait(false);
            BackupArchive.Write(destination, library, preferences);
        });
    }

    SettingsCenter? preferences;
    internal void ShowPreferences(bool storageTab = false, bool playbackTab = false, SettingsPage? selected = null)
    {
        var page = selected ?? (storageTab ? SettingsPage.Storage : playbackTab ? SettingsPage.Playback : SettingsPage.General);
        if (preferences != null) { preferences.Select(page); preferences.Win.Activate(); return; }
        preferences = new SettingsCenter(this);
        preferences.Select(page);
        preferences.Win.Show();
    }

    internal sealed partial class SettingsCenter
    {
        readonly Widget w;
        internal readonly PanelWindow Win;
        Settings S => w.S;
        Player P => w.P;
        Face F => w.F;
        readonly Button[] nav;
        static readonly string[] names = ["常规设置", "外观与动效", "播放与音量", "播放器联动", "音乐库", "账号管理", "存储与缓存", "关于"];
        static readonly string[] icons = ["\uE80F", "\uE790", "\uE767", "\uE71B", "\uE8F1", "\uE77B", "\uEDA2", "\uE946"];
        int current = -1;
        internal SettingsPage Current => (SettingsPage)current;
        internal int NextPage(bool backwards) => (current + (backwards ? nav.Length - 1 : 1)) % nav.Length;
        int version;
        bool alive = true;
        internal SettingsCenter(Widget widget)
        {
            w = widget;
            Win = new PanelWindow(w, F.Dark, "设置", "\uE713", 595, w.test);
            nav = names.Select((name, i) => Win.Navigation(name, icons[i], () => Select(i))).ToArray();
            var release = Win.Label("v" + ReleaseInfo.Version, 12, true, true);
            release.Margin = new Thickness(16, 0, 0, 7);
            Win.Sidebar(new DockPanel
            {
                Children = { release, Column(nav) }
            });
            DockPanel.SetDock(release, Dock.Bottom);
            Win.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Win.Close();
                if (e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                {
                    Select(NextPage(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
                    nav[current].Focus(); e.Handled = true;
                }
            };
            Win.Activated += (_, _) =>
            {
                if (F.Dark != Win.Dark) Win.Dispatcher.InvokeAsync(RefreshChoices);
            };
            Win.Closed += (_, _) =>
            {
                alive = false; ++version;
                w.preferences = null; Detach();
            };
        }

        internal void RefreshChoices()
        {
            if (!alive || current < 0) return;
            if (F.Dark != Win.Dark)
            {
                // A confirmation window owns its pending operation until it closes.
                if (!Win.IsEnabled || w.restoringSnapshot) return;
                Rebuild(Current);
            }
            else if (Current <= SettingsPage.Appearance) Select(current);
        }
        void Detach() { w.LinkUI = null; w.AccountUI = null; w.SyncUI = null; }
        internal void Select(SettingsPage page) => Select((int)page);
        internal void Select(int page)
        {
            if (!alive || page < 0 || page >= nav.Length) return;
            Detach(); ++version;
            if (current != page) Win.ScrollHome();
            current = page;
            for (int i = 0; i < nav.Length; i++)
            {
                nav[i].FontWeight = current == i ? FontWeights.Bold : FontWeights.Normal;
                System.Windows.Automation.AutomationProperties.SetItemStatus(nav[i], current == i ? "当前页面" : "");
                nav[i].Background = current == i ? Win.Paint(0xffeadc, 0x51403a) : Brushes.Transparent;
                nav[i].Foreground = current == i ? Win.Accent : Win.Muted;
            }
            switch (Current)
            {
                case SettingsPage.General: General(); break;
                case SettingsPage.Appearance: Appearance(); break;
                case SettingsPage.Playback: Playback(); break;
                case SettingsPage.Link: Link(); break;
                case SettingsPage.Library: Library(); break;
                case SettingsPage.Account: Account(); break;
                case SettingsPage.Storage: _ = Space(); break;
                case SettingsPage.About: About(); break;
            }
        }

        void Rebuild(SettingsPage index)
        {
            if (w.test && !Win.IsVisible) { Select(index); return; }
            var old = new Point(Win.Left + Win.Width / 2, Win.Top + Win.Height / 2);
            Win.Close();
            w.ShowPreferences(selected: index);
            w.preferences?.Win.PlaceAt(old);
        }
        void Page(params UIElement[] items)
        {
            var title = Win.Label(names[current], 19, true);
            title.Margin = new Thickness(4, 3, 0, 14);
            Win.Page([title, .. items]);
        }
        StackPanel Choice(string[] labels, int selected, Action<int> changed, bool repeat = false)
        {
            var buttons = labels.Select((name, i) =>
            {
                var button = Win.Button(name, () => { if (i != selected || repeat) changed(i); }, selected == i);
                System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected == i ? "已选择" : "");
                button.Padding = new Thickness(12, 6, 12, 6);
                if (selected == i)
                {
                    button.Background = Win.Paint(0x274866, 0xcbe6ff);
                    button.Foreground = Win.Paint(0xffffff, 0x18324b);
                }
                return button;
            }).ToArray();
            return Group(buttons);
        }
        Border Row(string title, string note, UIElement input)
        {
            var label = Win.Pair(title, note);
            if (input is not CheckBox toggle) return Win.Card(Line(label, input), 12);
            toggle.Tag = label;
            return Win.Card(toggle, 12);
        }
        Border Toggle(string title, string note, bool state, Action<bool> changed) =>
            Row(title, note, Win.Toggle(title, state, value => { changed(value); w.Save(); }));
        Slider Slider(string title, double from, double to, double value, double step)
        {
            var slider = new Slider
            {
                Minimum = from,
                Maximum = to,
                Value = Clamp(value, from, to),
                Template = LevelBar,
                IsSnapToTickEnabled = true,
                TickFrequency = step,
                SmallChange = step,
                LargeChange = 5 * step,
                IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 201
            };
            Interactive(slider);
            System.Windows.Automation.AutomationProperties.SetName(slider, title);
            return slider;
        }
        void Confirm(string title, string note, string accept, Func<Task> apply) =>
            BuildConfirmation(title, note, accept, apply).ShowDialog();
        internal PanelWindow BuildConfirmation(string title, string note, string accept, Func<Task> apply)
        {
            var prompt = new PanelWindow(Win, F.Dark, title, "\uE7BA", 255, w.test);
            var action = prompt.Button(accept, null, true);
            var cancel = prompt.Button("取消", prompt.Close);
            var message = prompt.Label(note);
            message.MinHeight = 61;
            prompt.Page(prompt.Card(message), Line(prompt.Label(""), Group(cancel, action)));
            bool busy = false;
            prompt.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !busy) prompt.Close(); };
            prompt.Closing += (_, args) => args.Cancel = busy;
            action.Bind(async () =>
            {
                if (busy || !action.IsEnabled) return;
                busy = true;
                foreach (var button in new[] { action, cancel, prompt.CloseButton })
                    Available(button, false, "请等待当前操作完成");
                message.Text = "正在处理…";
                try
                {
                    await apply();
                    busy = false; prompt.Close();
                }
                catch
                {
                    busy = false;
                    action.Visibility = Visibility.Collapsed;
                    Available(cancel, true, ""); Available(prompt.CloseButton, true, "");
                    cancel.Content = "关闭";
                    message.Text = "未能完成，请检查备份、磁盘空间或文件权限，并核对当前音乐库。";
                }
            });
            return prompt;
        }

        void General()
        {
            bool reverting = false;
            CheckBox? startup = null;
            startup = Win.Toggle("开机自动启动", !w.test && StartupPreference.Enabled, enabled =>
            {
                if (w.test || reverting || StartupPreference.TrySet(enabled)) return;
                reverting = true;
                try { startup!.IsChecked = StartupPreference.Enabled; }
                finally { reverting = false; }
                w.Hint("启动项未能修改，请检查权限");
            });
            var placement = Choice(["嵌入桌面", "悬浮"], S.Desktop ? 0 : 1, i => { w.SetDesktop(i == 0); Select(SettingsPage.General); });
            var reset = Win.Button("还原默认偏好", () =>
            {
                bool done = false;
                Confirm("还原默认偏好", "恢复默认外观、播放和桌面偏好。保留音乐库、收藏、队列、账号登录和系统启动项。", "确认还原",
                    () => { w.ResetPreferences(); done = true; return Task.CompletedTask; });
                if (done) Rebuild(SettingsPage.General);
            });
            Available(reset, !w.settingsStore.ReadOnly && !w.libraryReadOnly, "当前以只读方式打开，暂时无法还原偏好");
            Page(
                Row("开机自动启动", "登录 Windows 后显示组件，保持暂停", startup),
                Row("桌面模式", S.Desktop ? "按 Win + D 后仍可操作唱片" : "可在右键菜单中置顶", placement),
                Toggle("锁定位置", "防止拖动唱片时移动组件", S.LockPosition, b => S.LockPosition = b),
                Toggle("边缘吸附", "靠近当前屏幕的工作区边缘时对齐", S.SnapEdges, b => S.SnapEdges = b),
                Toggle("记住窗口位置", "按显示器和相对位置恢复", S.RememberPosition, b => S.RememberPosition = b),
                Win.Card(Line(Win.Label("窗口与偏好", 14, true), Group(Win.Button("移回主屏", () => { w.Home(); w.Reveal(); w.Save(); }), reset)), 11));
        }
        void Appearance()
        {
            var disc = Choice(["黑胶", "CD"], F.Cd ? 1 : 0, i => { if (F.Cd != (i == 1)) w.Switch(); Select(SettingsPage.Appearance); });
            var theme = Choice(["浅色", "深色", "跟随系统"], S.FollowSystem ? 2 : F.Dark ? 1 : 0, i =>
            {
                S.FollowSystem = i == 2;
                F.Dark = S.FollowSystem ? WindowsTheme.Dark : i == 1;
                w.Wake(); w.Save(); Rebuild(SettingsPage.Appearance);
            });
            var view = Choice(["完整", "迷你", "纯唱片", "悬停黑胶"], (int)S.Layout, i => { w.SetLayout((PlayerLayout)i); Select(SettingsPage.Appearance); });
            var motion = Choice(["精致", "节能", "关闭"], (int)S.Motion, i => { S.Motion = (MotionQuality)i; w.Wake(); w.Save(); Select(SettingsPage.Appearance); });
            var size = Slider("组件大小", Settings.MinZoom * 100, Settings.MaxZoom * 100, 100 * S.Zoom, 1);
            var sizeText = Win.Label($"{S.Zoom:P0}", 13, true);
            sizeText.MinWidth = 45;
            size.ValueChanged += (_, _) =>
            {
                w.Zoom(size.Value / 100);
                sizeText.Text = $"{S.Zoom:P0}";
                if (Abs(size.Value - S.Zoom * 100) > .01) size.Value = S.Zoom * 100;
            };
            var opacity = Slider("玻璃不透明度", 45, 100, S.GlassOpacity * 100, 1);
            var pct = Win.Label($"{S.GlassOpacity:P0}", 13, true);
            pct.MinWidth = 45;
            opacity.ValueChanged += (_, _) =>
            {
                F.OpacityPreference = S.GlassOpacity = opacity.Value / 100;
                pct.Text = $"{S.GlassOpacity:P0}"; w.Wake();
                w.SaveAfterGesture();
            };
            var tint = Win.Toggle("专辑取色", S.TintFromArt, b =>
            {
                F.TintFromArt = S.TintFromArt = b; F.UpdateColor(); w.Wake(); w.Save();
            });
            var energy = Win.Toggle("遮挡节能", S.SaveEnergy, b => { S.SaveEnergy = b; w.CheckVisibility(); w.Wake(); w.Save(); });
            tint.Margin = new Thickness(0, 0, 20, 0);
            energy.Margin = new Thickness(20, 0, 0, 0);
            tint.Tag = Win.Label("专辑取色", 14, true);
            energy.Tag = Win.Label("遮挡节能", 14, true);
            var controls = Win.Card(Column(
                Line(Win.Label("组件大小", 14, true), Group(Win.Button("默认", () => size.Value = Settings.DefaultZoom * 100), size, sizeText)),
                Line(Win.Label("玻璃不透明度", 14, true), Group(opacity, pct))), 11);
            Page(
                Row("唱片", "保留专辑封面，切换时不中断播放", disc),
                Row("组件形态", S.Layout == PlayerLayout.HoverVinyl ? "移到黑胶上查看当前歌曲" : "双击紧凑唱片恢复完整模式", view),
                Row("主题", "根据桌面光线选择玻璃底色", theme),
                Row("动效", "节能模式目标为每秒 30 帧", motion),
                controls,
                Win.Card(new System.Windows.Controls.Primitives.UniformGrid
                {
                    Rows = 1,
                    Columns = 2,
                    Children = { tint, energy }
                }, 11));
        }
    }
}
