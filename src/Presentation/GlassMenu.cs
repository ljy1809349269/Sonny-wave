using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace SonnyWave;

internal partial class MenuTheme : ResourceDictionary
{
    internal MenuTheme() => InitializeComponent();
}

// Keep MenuBase's mouse capture, keyboard, submenu, focus and dismissal behavior.
// Only the drawing and the command model are shared by the four menus.
internal sealed class GlassMenu : ContextMenu
{
    internal sealed class Entry : MenuItem
    {
        internal bool HasAction { get; }
        internal Entry(Action? execute)
        {
            HasAction = execute != null;
            if (execute == null) return;
            Click += (_, e) =>
            {
                if (e.OriginalSource != this || !IsEnabled || HasItems) return;
                e.Handled = true;
                execute();
            };
        }
    }
    readonly MenuTheme theme = new();
    internal GlassMenu(bool dark, MotionQuality motion, string caption, double availableHeight)
    {
        static Color Rgb(int value, byte alpha = 255) =>
            Color.FromArgb(alpha, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        void Brush(string name, int light, int night, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Rgb(dark ? night : light, alpha));
            brush.Freeze();
            Resources.Add(name, brush);
        }
        var glass = new LinearGradientBrush(Rgb(dark ? 0x273f59 : 0xf1f8ff, 248),
            Rgb(dark ? 0x182f48 : 0xdcebfb, 247), 68);
        glass.Freeze();
        Resources.Add("MenuGlass", glass);
        Brush("MenuRim", 0xffffff, 0xb8d9fa, dark ? (byte)110 : (byte)245);
        Brush("MenuInk", 0x152b43, 0xf4f9ff);
        Brush("MenuSecondary", 0x466181, 0xc5daed);
        Brush("MenuLine", 0x7492ad, 0x99c2df, 67);
        Brush("MenuAccent", 0xab450e, 0xffb383);
        Brush("MenuHover", 0xffffff, 0x39536f, 206);
        Brush("MenuSelected", 0xffe7d5, 0x56423b);
        Resources.Add("MenuAnimation", motion == MotionQuality.Smooth && SystemParameters.ClientAreaAnimation ?
            PopupAnimation.Fade : PopupAnimation.None);
        Resources.Add("MenuExtent", Clamp(availableHeight - 92, 135, 795));
        Style = (Style)theme["GlassMenu"];
        Placement = PlacementMode.MousePoint;
        StaysOpen = false;
        Tag = caption;
        AutomationProperties.SetName(this, "Sonny wave · " + caption);
    }

    internal MenuItem Add(ItemsControl parent, string text, Action? action = null, string shortcut = "",
        bool check = false, string icon = "", bool enabled = true)
    {
        var item = new Entry(action)
        {
            Style = (Style)theme["GlassItem"],
            Header = text,
            InputGestureText = shortcut,
            IsChecked = check,
            Icon = icon,
            IsEnabled = enabled
        };
        AutomationProperties.SetName(item, text);
        if (text.Length > 18) item.ToolTip = text;
        if (!enabled) PanelWindow.Available(item, false, text);
        parent.Items.Add(item);
        return item;
    }
    internal void Divide(ItemsControl? parent = null) =>
        (parent ?? this).Items.Add(new Separator { Style = (Style)theme["GlassDivider"] });
}

internal sealed partial class Widget
{
    GlassMenu? activeMenu;

    internal GlassMenu NewMenu(string caption, bool fromTray = false)
    {
        var display = CurrentDisplay;
        if (fromTray && !test)
        {
            // The taskbar may be on a different, smaller screen than the widget.
            display = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        }
        return new(F.Dark, S.Motion, caption, BoundsOf(display).Height);
    }

    void OpenMenu(GlassMenu menu, bool keyboard = false)
    {
        if (closed) return;
        if (activeMenu != null) activeMenu.IsOpen = false;
        Drawer.CancelConfirmation();
        CancelPress();
        activeMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (activeMenu != menu) return;
            activeMenu = null;
            DropHover();
            Wake();
        };
        if (PresentationSource.FromVisual(F) != null) menu.PlacementTarget = F;
        if (keyboard)
        {
            menu.Placement = PlacementMode.RelativePoint;
            var scale = F.CanvasScale;
            int index = Drawer.KeyboardRow;
            var row = index < 0 ? 0 : Clamp(ShelfLayout.Row(Drawer, index).Top + Drawer.RowHeight / 2,
                Drawer.Start, Drawer.Start + Drawer.View);
            bool target = Drawer.Open && !Drawer.Catalog && index >= 0;
            var anchor = target ? new Point(Drawer.ShiftX + 325 * Drawer.Scale,
                Drawer.ShiftY + (Drawer.Top + Drawer.Slide + row) * Drawer.Scale) :
                new Point(F.VinylMode ? F.X : F.DesignWidth * .5, F.Y);
            menu.HorizontalOffset = scale * (anchor.X - F.Dock.Bounds.X);
            menu.VerticalOffset = scale * (anchor.Y + Drawer.Offset - F.Dock.Bounds.Y);
        }
        menu.IsOpen = true;
        if (keyboard && menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEnabled) is { } first)
            menu.Dispatcher.InvokeAsync(() => { if (menu.IsOpen) first.Focus(); });
    }
}
