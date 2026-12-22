using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Animation;

namespace SonnyWave;

// A control can be constructed before its page is wired. Leave it disabled
// until a single action is attached, including deferred or async actions.
internal sealed class GlassButton : Button
{
    Action? execute;
    internal bool HasAction => execute != null;
    internal GlassButton()
    {
        IsEnabled = false;
        Click += (_, _) => { if (IsEnabled) execute?.Invoke(); };
    }
    internal void Bind(Action action)
    {
        if (execute != null) throw new InvalidOperationException("The button already has an action");
        execute = action; IsEnabled = true;
    }
}

// Reusable WPF chrome for the player tools. Content uses actual keyboard-focusable controls.
internal sealed class PanelWindow : Window
{
    readonly bool dark;
    internal bool Dark => dark;
    public Brush Ink => Paint(0x162d45, 0xf0f6ff);
    public Brush Muted => Paint(0x49647d, 0xb4cce3);
    public Brush Accent => Paint(0xb9440d, 0xffb27c);
    public Brush Paper => Paint(0xf8fbff, 0x314a65);
    public Brush Soft => Paint(0xe1edf9, 0x203851);
    readonly StackPanel body = new();
    readonly DockPanel shell = new() { Margin = new Thickness(23, 18, 23, 20) };
    readonly ScrollViewer scroll;
    internal readonly Button CloseButton;
    readonly double designHeight;
    double designWidth = 556;
    internal Rect WorkArea { get; private set; }
    internal void Fit(Rect available)
    {
        WorkArea = available;
        double roomX = Max(1, available.Width - 24), roomY = Max(1, available.Height - 24);
        double factor = Min(1, Min(roomX / designWidth, roomY / designHeight));
        Width = designWidth * factor;
        Height = designHeight * factor;
        ((FrameworkElement)Content).LayoutTransform = factor < 1 ? new ScaleTransform(factor, factor) : Transform.Identity;
    }
    internal void PlaceAt(Point center)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var at = DesktopGeometry.Place(WorkArea, new Size(Width, Height),
            center - new Vector(Width / 2, Height / 2), false);
        Left = at.X; Top = at.Y;
    }
    internal static void Available(FrameworkElement item, bool enabled, string reason)
    {
        item.IsEnabled = enabled;
        item.ToolTip = enabled ? null : reason;
        ToolTipService.SetShowOnDisabled(item, true);
        AutomationProperties.SetHelpText(item, enabled ? "" : reason);
    }
    internal static void Interactive(Control item, Cursor? pointer = null)
    {
        pointer ??= Cursors.Hand;
        item.Cursor = item.IsEnabled ? pointer : Cursors.Arrow;
        item.IsEnabledChanged += (_, _) => item.Cursor = item.IsEnabled ? pointer : Cursors.Arrow;
        ToolTipService.SetShowOnDisabled(item, true);
    }
    public PanelWindow(Window owner, bool night, string caption, string icon, double height, bool hidden = false)
    {
        dark = night;
        Title = "Sonny wave · " + caption;
        designHeight = height;
        WorkArea = owner switch
        {
            PanelWindow parent => parent.WorkArea,
            Widget widget when !hidden => widget.ToolsArea,
            _ => SystemParameters.WorkArea
        };
        FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 14; Foreground = Ink;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true; SnapsToDevicePixels = true; ShowActivated = !hidden;
        if (!hidden) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterScreen; }
        else { Left = -29000; Top = -29000; }
        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 14), Cursor = Cursors.SizeAll, Background = Brushes.Transparent };

        var close = CloseButton = Button("×", () => Close());
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (close.IsMouseOver || !IsVisible || e.LeftButton != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { /* Released before the native drag started. */ }
        };
        close.Width = 34; close.FontSize = 21; close.Padding = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetName(close, "关闭");
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        var badge = Label(icon, 20, true); badge.FontFamily = new FontFamily("Segoe MDL2 Assets"); badge.Foreground = Accent;
        badge.Margin = new Thickness(0, 0, 12, 0); header.Children.Add(badge);
        var title = Label(caption, 21, true); header.Children.Add(title);
        var brand = Label("Sonny wave", 13, true, true); brand.Margin = new Thickness(14, 6, 0, 0); header.Children.Add(brand);
        DockPanel.SetDock(header, Dock.Top); shell.Children.Add(header);
        scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };
        shell.Children.Add(scroll);
        Content = new Border
        {
            Padding = new Thickness(1),
            BorderThickness = new Thickness(1),
            BorderBrush = Paint(0xffffff, 0x67829b),
            CornerRadius = new CornerRadius(24),
            Background = new LinearGradientBrush(((SolidColorBrush)Paint(0xf0f7ff, 0x243e59)).Color, ((SolidColorBrush)Paint(0xd3e7fb, 0x14273e)).Color, 58),
            Child = shell
        };
        var root = (FrameworkElement)Content;
        root.Resources.Add("MenuSecondary", Muted);
        root.Resources.Add("MenuAccent", Accent);
        root.Resources.Add(typeof(ScrollBar), new MenuTheme()["MenuScrollBar"]);
        Fit(WorkArea);
        if (!hidden) PlaceAt(new(WorkArea.Left + WorkArea.Width / 2, WorkArea.Top + WorkArea.Height / 2));
        if (!hidden && SystemParameters.ClientAreaAnimation && owner is not Widget { S.Motion: MotionQuality.Off })
            Loaded += (_, _) => BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }
    internal void Sidebar(UIElement navigation)
    {
        designWidth = 782;
        var side = new Border
        {
            Child = navigation,
            Padding = new Thickness(7, 10, 7, 11),
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(dark ? Color.FromArgb(93, 9, 28, 47) : Color.FromArgb(98, 248, 253, 255)),
            Width = 165,
            Margin = new Thickness(0, 0, 20, 0)
        };
        DockPanel.SetDock(side, Dock.Left);
        shell.Children.Insert(shell.Children.Count - 1, side);
        Fit(WorkArea);
        if (Owner != null) PlaceAt(new(WorkArea.Left + WorkArea.Width / 2, WorkArea.Top + WorkArea.Height / 2));
    }
    internal void ScrollHome() => scroll.ScrollToTop();
    public void Page(params UIElement[] items)
    {
        var previous = body.IsKeyboardFocusWithin ? Keyboard.FocusedElement as Control : null;
        body.Children.Clear();
        foreach (var item in items) body.Children.Add(item);
        if (previous == null || !IsVisible) return;
        var label = previous is Button b ? b.Content as string : AutomationProperties.GetName(previous);
        if (string.IsNullOrEmpty(label)) return;
        bool Restore(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                if (child is Control c && c.GetType() == previous.GetType() && c.IsEnabled && c.IsVisible &&
                    (c is Button action ? action.Content as string : AutomationProperties.GetName(c)) == label)
                    return c.Focus();
                if (Restore(child)) return true;
            }
            return false;
        }
        Restore(body);
    }
    public Brush Paint(int day, int night)
    {
        return ColorBrush(dark ? night : day);
    }
    static SolidColorBrush ColorBrush(int n) => new SolidColorBrush(Color.FromRgb((byte)(n >> 16), (byte)(n >> 8), (byte)n));
    public TextBlock Label(string value, double size = 14, bool bold = false, bool muted = false) =>
        new()
        {
            Text = value,
            Foreground = muted ? Muted : Ink,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
    public Border Card(UIElement child, int pad = 14) => new()
    {
        Background = Paper,
        Padding = new Thickness(pad),
        CornerRadius = new CornerRadius(15),
        Margin = new Thickness(0, 0, 0, 10),
        Child = child
    };
    public static StackPanel Column(params UIElement[] children)
    {
        var box = new StackPanel();
        foreach (var child in children) box.Children.Add(child);
        return box;
    }
    public static DockPanel Line(UIElement left, UIElement right)
    {
        var line = new DockPanel();
        DockPanel.SetDock(right, Dock.Right); line.Children.Add(right); line.Children.Add(left); return line;
    }
    public static StackPanel Group(params UIElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items) { if (item is FrameworkElement c && panel.Children.Count > 0) c.Margin = new Thickness(6, 0, 0, 0); panel.Children.Add(item); }
        return panel;
    }
    public StackPanel Pair(string head, string note)
    {
        var sub = Label(note, 12, false, true); sub.Margin = new Thickness(0, 4, 4, 0);
        return Column(Label(head, 14, true), sub);
    }
    static readonly ControlTemplate SwitchStyle = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
          <DockPanel Background="Transparent" LastChildFill="True">
          <Grid DockPanel.Dock="Right" Background="Transparent" Width="48" Height="32" VerticalAlignment="Center">
            <Border x:Name="track" Width="42" Height="24" CornerRadius="12" Background="#857898B3"
                BorderThickness="1" BorderBrush="Transparent"/>
            <Ellipse x:Name="knob" Height="18" Width="18" Margin="6,0,0,0" Fill="White" HorizontalAlignment="Left"/>
          </Grid>
          <ContentPresenter Content="{TemplateBinding Tag}" VerticalAlignment="Center"/>
          </DockPanel>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="track" Property="Background" Value="#E96B27"/>
                <Setter TargetName="knob" Property="HorizontalAlignment" Value="Right"/>
                <Setter TargetName="knob" Property="Margin" Value="0,0,6,0"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="track" Property="BorderBrush" Value="#8B3912"/></Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="track" Property="Opacity" Value=".84"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".45"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal static CheckBox ToggleControl(string name, bool enabled)
    {
        var check = new CheckBox
        {
            Content = name,
            Template = SwitchStyle,
            IsChecked = enabled,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };
        Interactive(check);
        AutomationProperties.SetName(check, name);
        return check;
    }
    internal CheckBox Toggle(string name, bool enabled, Action<bool> change)
    {
        var check = ToggleControl(name, enabled);
        // UI Automation can toggle a checkbox without raising Button.Click.
        // Bind once to the state transition, after setting its initial value.
        check.Checked += (_, _) => change(true);
        check.Unchecked += (_, _) => change(false);
        return check;
    }

    static readonly ControlTemplate NavButton = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="bg" CornerRadius="12" Background="{TemplateBinding Background}" BorderThickness="1" BorderBrush="Transparent">
            <Grid>
              <Border x:Name="marker" Visibility="Collapsed" HorizontalAlignment="Left" VerticalAlignment="Center"
                  CornerRadius="1.5" Width="3" Height="19" Background="{TemplateBinding Foreground}"/>
              <StackPanel Orientation="Horizontal" Margin="13,0,0,0" VerticalAlignment="Center">
                <TextBlock FontFamily="Segoe MDL2 Assets" FontSize="16" Text="{TemplateBinding Tag}" VerticalAlignment="Center" Margin="0,0,12,0"/>
                <ContentPresenter VerticalAlignment="Center"/>
              </StackPanel>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="FontWeight" Value="Bold"><Setter TargetName="marker" Property="Visibility" Value="Visible"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="bg" Property="BorderBrush" Value="#DF773E"/></Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="bg" Property="BorderBrush" Value="#8EDF9366"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="bg" Property="Opacity" Value=".7"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal Button Navigation(string caption, string glyph, Action select)
    {
        var result = Button(caption, select);
        result.Tag = glyph;
        result.FontSize = 14; result.Height = 44;
        result.Template = NavButton;
        result.Margin = new Thickness(0, 0, 0, 6);
        return result;
    }
    static readonly ControlTemplate Rounded = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="bg" CornerRadius="11" Background="{TemplateBinding Background}" BorderThickness="1" BorderBrush="Transparent" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="bg" Property="BorderBrush" Value="#E97831"/></Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="bg" Property="BorderBrush" Value="#E99057"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="bg" Property="Opacity" Value=".7"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="bg" Property="Opacity" Value=".5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    public GlassButton Button(string caption, Action? act, bool primary = false) => ActionButton(dark, caption, act, primary);
    internal static GlassButton ActionButton(bool night, string caption, Action? act, bool primary = false)
    {
        var b = new GlassButton
        {
            Content = caption,
            MinHeight = 34,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary ? Brushes.White : ColorBrush(night ? 0xf0f6ff : 0x162d45),
            Background = ColorBrush(primary ? (night ? 0xb4420b : 0xb9440d) : (night ? 0x203851 : 0xe1edf9)),
            Padding = new Thickness(14, 6, 14, 6),
            Cursor = Cursors.Hand,
            Template = Rounded
        };
        Interactive(b);
        if (act != null) b.Bind(act);
        return b;
    }
}
