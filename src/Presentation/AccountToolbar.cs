using System.Windows.Automation;
using System.Windows.Controls;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

// The native WebView is hosted below this WPF control. Its bounds follow the
// actual arranged toolbar, including a second line on narrow displays.
internal sealed class AccountToolbar : Border
{
    internal readonly CheckBox Remember;
    internal event Action? RememberChanged;
    internal readonly TextBlock Status;
    internal readonly Button Reload, Logout, Cancel;
    internal event Action? ReloadRequested, ConfirmedSignOut;
    internal bool Confirming => Cancel.Visibility == Visibility.Visible;
    readonly DockPanel row = new();
    readonly StackPanel actions;
    readonly Brush ink, muted, accent;
    readonly TextBlock heading;
    bool signedIn;

    internal AccountToolbar(string platform, bool night, bool remember)
    {
        SolidColorBrush Paint(int light, int dark)
        {
            int rgb = night ? dark : light;
            return new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        }
        TextBlock.SetFontFamily(this, new("Microsoft YaHei UI"));
        ink = Paint(0x152b43, 0xf4f9ff);
        muted = Paint(0x425d79, 0xc6daed);
        accent = Paint(0xb3440e, 0xffb683);
        Background = new LinearGradientBrush(Paint(0xf1f8ff, 0x243f5b).Color, Paint(0xd8ebfc, 0x142b43).Color, 32);
        Padding = new Thickness(17, 11, 17, 12);
        BorderBrush = Paint(0xc3d8e9, 0x3f5a73);
        BorderThickness = new Thickness(0, 0, 0, 1);
        VerticalAlignment = VerticalAlignment.Top;
        heading = new TextBlock { Text = platform, FontWeight = FontWeights.SemiBold, FontSize = 16, Foreground = ink };
        Status = new TextBlock { Foreground = muted, FontSize = 13, Margin = new Thickness(0, 4, 4, 0), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(Status, "AccountStatus");
        AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
        const string caption = "在本机记住登录";
        Remember = ToggleControl(caption, remember);
        Remember.Checked += (_, _) => RememberChanged?.Invoke();
        Remember.Unchecked += (_, _) => RememberChanged?.Invoke();
        Remember.Tag = new TextBlock
        {
            Text = caption,
            FontSize = 13,
            Foreground = ink,
            Margin = new Thickness(3, 0, 7, 0)
        };
        Remember.ToolTip = "请在扫码前选择，更改此项会重新载入官网";
        AutomationProperties.SetName(Remember, platform + " · 记住登录");
        Reload = ActionButton(night, "重新加载", () => { ResetConfirmation(); ReloadRequested?.Invoke(); });
        Logout = ActionButton(night, "退出登录", RequestSignOut);
        Cancel = ActionButton(night, "取消", ResetConfirmation);
        actions = Group(Remember, Reload, Cancel, Logout);
        actions.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(actions);
        var content = Column(heading, Status);
        content.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(content);
        Child = row;
        ResetConfirmation();
        ShowState(false, "重新加载", true);
    }
    protected override Size MeasureOverride(Size available)
    {
        bool narrow = available.Width < 690;
        var side = narrow ? Dock.Bottom : Dock.Right;
        if (DockPanel.GetDock(actions) != side)
        {
            DockPanel.SetDock(actions, side);
            actions.Margin = narrow ? new Thickness(0, 9, 0, 0) : new Thickness(14, 0, 0, 0);
        }
        return base.MeasureOverride(available);
    }
    internal void ShowState(bool signed, string caption, bool enabled)
    {
        if (signedIn != signed || !enabled) ResetConfirmation();
        signedIn = signed;
        Remember.Visibility = signed ? Visibility.Collapsed : Visibility.Visible;
        Logout.Visibility = signed ? Visibility.Visible : Visibility.Collapsed;
        Reload.Content = caption;
        Available(Reload, enabled, "正在处理，请稍候");
        Available(Logout, enabled, "正在处理，请稍候");
    }
    internal void ShowHeartReview(bool enabled)
    {
        ResetConfirmation();
        ShowState(true, "核对并返回", enabled);
        Logout.Visibility = Visibility.Collapsed;
    }
    void RequestSignOut()
    {
        if (!signedIn) return;
        if (!Confirming)
        {
            Cancel.Visibility = Visibility.Visible;
            Logout.Content = "确认退出";
            Logout.Foreground = accent;
            Reload.Visibility = Visibility.Collapsed;
            return;
        }
        ResetConfirmation();
        ConfirmedSignOut?.Invoke();
    }
    internal void ResetConfirmation()
    {
        Cancel.Visibility = Visibility.Collapsed;
        Logout.Content = "退出登录";
        Logout.Foreground = ink;
        Reload.Visibility = Visibility.Visible;
    }

    internal static void Position(Window win, Rect work, Size preferred, Size minimum)
    {
        double width = Max(1, work.Width - 24), height = Max(1, work.Height - 24);
        win.MinWidth = Min(minimum.Width, width);
        win.MinHeight = Min(minimum.Height, height);
        win.Width = Min(preferred.Width, width); win.Height = Min(preferred.Height, height);
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = work.Left + (work.Width - win.Width) / 2;
        win.Top = work.Top + (work.Height - win.Height) / 2;
    }
}
