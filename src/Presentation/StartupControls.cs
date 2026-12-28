using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Controls;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    const string StartupLabel = "开机自启动";
    internal StartupEntry? Startup { get; set; }
    Action<StartupState, bool>? StartupUI;
    StartupState ReadStartup() => Startup?.Read() ?? (test ? StartupState.Off : StartupState.Unavailable);

    void SetStartup(bool enable, bool fromMenu)
    {
        var state = Startup?.Set(enable) ?? ReadStartup();
        bool failed = enable ? state == StartupState.Off :
            state is StartupState.On or StartupState.Registered or StartupState.DisabledByWindows;
        bool needsHelp = failed || state is not (StartupState.Off or StartupState.On);
        if (needsHelp && fromMenu && !test)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (closed) return;
                ShowPreferences(selected: SettingsPage.General);
                StartupUI?.Invoke(ReadStartup(), failed);
            });
            return;
        }
        StartupUI?.Invoke(state, failed);
        if (fromMenu && shown && !needsHelp)
            Hint(enable ? "已开启自启动 · 登录后显示组件" : "已关闭开机自启动");
    }

    void AddStartupItem(GlassMenu menu)
    {
        var state = ReadStartup();
        string status = state switch
        {
            StartupState.On => "已开启",
            StartupState.Off => "已关闭",
            StartupState.DisabledByWindows => "系统已停用",
            StartupState.Registered => "待核对",
            _ => "查看详情"
        };
        void ToggleOrReview()
        {
            if (state is StartupState.On or StartupState.Off)
                SetStartup(state == StartupState.Off, fromMenu: true);
            else Dispatcher.InvokeAsync(() => { if (!test && !closed) ShowPreferences(selected: SettingsPage.General); });
        }
        var item = menu.Add(menu, StartupLabel, ToggleOrReview, status, state == StartupState.On, "\uE823");
        AutomationProperties.SetItemStatus(item, status);
    }

    sealed partial class SettingsCenter
    {
        internal void RefreshStartup()
        {
            if (alive && Current == SettingsPage.General) w.StartupUI?.Invoke(w.ReadStartup(), false);
        }

        Border StartupCard()
        {
            bool syncing = false;
            var toggle = Win.Toggle(StartupLabel, false, enabled =>
            {
                if (!syncing) w.SetStartup(enabled, fromMenu: false);
            });
            var card = Win.Card(toggle, 12);
            void Render(StartupState state, bool failed)
            {
                if (state is StartupState.On or StartupState.Off)
                {
                    bool on = state == StartupState.On;
                    string note = failed ? (on ? "未能关闭，启动项仍在。请检查权限。" : "未能开启，请检查当前账户的写入权限。") :
                        on ? "已开启 · 登录后显示桌面组件，保持暂停" : "登录 Windows 后显示桌面组件，保持暂停";
                    syncing = true;
                    try { toggle.IsChecked = on; }
                    finally { syncing = false; }
                    toggle.Tag = Win.Pair(StartupLabel, note);
                    AutomationProperties.SetHelpText(toggle, note);
                    AutomationProperties.SetItemStatus(toggle, on ? "已开启" : "已关闭");
                    card.Child = toggle;
                    return;
                }

                var reason = failed ? "移除失败，请检查当前账户的写入权限。" : state switch
                {
                    StartupState.DisabledByWindows => "Windows 已停用，请在系统中开启。",
                    StartupState.Registered => "已登记，请在系统中核对启用状态。",
                    StartupState.Conflict => "已有其他同名启动项，未覆盖。",
                    StartupState.PathTooLong => "程序路径过长，请移到较短的目录。",
                    _ => "无法读取启动项，请检查程序名称和权限。"
                };
                var message = Win.Label(reason, 12, false, true);
                message.Margin = new Thickness(0, 4, 4, 0);
                var system = Win.Button("系统设置", () =>
                {
                    try
                    {
                        if (!w.test) Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose();
                    }
                    catch { message.Text = "可在 Windows 设置 → 应用 → 启动中核对。"; }
                });
                system.ToolTip = "打开 Windows 设置中的「启动」页";
                var actions = state is StartupState.DisabledByWindows or StartupState.Registered
                    ? Group(Win.Button("移除启动项", () => w.SetStartup(false, fromMenu: false)), system)
                    : Group(system);
                card.Child = Line(Column(Win.Label(StartupLabel, 14, true), message), actions);
            }
            w.StartupUI = Render;
            Render(w.ReadStartup(), false);
            return card;
        }
    }
}
