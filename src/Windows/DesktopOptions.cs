using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace SonnyWave;

internal static class WindowsTheme
{
    internal static bool Dark
    {
        get
        {
            try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
            catch { return false; }
        }
    }
}

// Registration is a deliberate action in the settings window. Never import or
// register an executable path from a backup, the clipboard or a playlist.
internal static class StartupPreference
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Value = "Sonny wave";
    static string Command => "\"" + Environment.ProcessPath + "\" --startup";
    internal static bool Enabled
    {
        get
        {
            try { using var run = Registry.CurrentUser.OpenSubKey(Key); return run?.GetValue(Value) as string == Command; }
            catch { return false; }
        }
    }
    internal static bool TrySet(bool enabled)
    {
        try
        {
            if (!string.Equals(Path.GetFileName(Environment.ProcessPath), "Sonny wave.exe", StringComparison.OrdinalIgnoreCase)) return false;
            using var run = Registry.CurrentUser.CreateSubKey(Key);
            if (run.GetValue(Value) is string other && other != Command) return false;
            if (enabled) run.SetValue(Value, Command, RegistryValueKind.String);
            else run.DeleteValue(Value, false);
            return Enabled == enabled;
        }
        catch { return false; }
    }
}

internal static class DesktopGeometry
{
    internal static Point Place(Rect bounds, Size size, Point at, bool snap)
    {
        double x = Clamp(at.X, bounds.Left, Max(bounds.Left, bounds.Right - size.Width));
        double y = Clamp(at.Y, bounds.Top, Max(bounds.Top, bounds.Bottom - size.Height));
        if (snap)
        {
            if (x - bounds.Left <= 18) x = bounds.Left;
            else if (bounds.Right - (x + size.Width) <= 18) x = Max(bounds.Left, bounds.Right - size.Width);
            if (y - bounds.Top <= 18) y = bounds.Top;
            else if (bounds.Bottom - (y + size.Height) <= 18) y = Max(bounds.Top, bounds.Bottom - size.Height);
        }
        return new(x, y);
    }
    internal static ScreenLocation Remember(string device, Rect bounds, Size size, Point at) =>
        new(device, Clamp((at.X - bounds.Left) / Max(1, bounds.Width - size.Width), 0, 1),
            Clamp((at.Y - bounds.Top) / Max(1, bounds.Height - size.Height), 0, 1));
    internal static Point Restore(ScreenLocation spot, Rect bounds, Size size) =>
        Place(bounds, size, new(bounds.Left + Max(0, bounds.Width - size.Width) * spot.Horizontal,
            bounds.Top + Max(0, bounds.Height - size.Height) * spot.Vertical), false);
}

internal sealed partial class Widget
{
    bool occluded;
    double DesktopScale => desktop != null || S.Desktop && !IsVisible ? DesktopLayer.Scale : VisualTreeHelper.GetDpi(F).DpiScaleX;
    internal Point PlayerOrigin => drag?.Position ?? RestOrigin;
    Point RestOrigin => F.VinylMode
        ? new(Left - F.Dock.Bounds.X * S.Zoom, Top - F.Dock.Bounds.Y * S.Zoom)
        : new(Left, Top + Drawer.Offset * Width / F.DesignWidth);
    internal Size PlayerSize => new(S.Zoom * F.DesignWidth, S.Zoom * F.DesignHeight);
    Point PlayerCenter => PlayerOrigin + new Vector(PlayerSize.Width / 2, PlayerSize.Height / 2);
    Forms.Screen ScreenAt(double x, double y) =>
        Forms.Screen.FromPoint(new System.Drawing.Point((int)Round(x * DesktopScale), (int)Round(y * DesktopScale)));
    Rect BoundsOf(Forms.Screen monitor, bool full = false)
    {
        var area = full ? monitor.Bounds : monitor.WorkingArea;
        var factor = DesktopScale;
        return new(area.X / factor, area.Y / factor, area.Width / factor, area.Height / factor);
    }
    internal Rect ToolsArea => BoundsOf(CurrentDisplay);
    Forms.Screen CurrentDisplay => ScreenAt(PlayerCenter.X, PlayerCenter.Y);

    void PlacePlayer(Point at)
    {
        if (F.VinylMode) { ArrangeVinyl(at); return; }
        Left = at.X;
        if (Drawer.Open || Drawer.Amount > 0) ArrangeDrawer(at.Y);
        else { Top = at.Y - Drawer.Offset * Width / F.DesignWidth; Reposition(); }
    }

    bool fittingVinyl;
    void ArrangeVinyl(Point at)
    {
        if (fittingVinyl) return;
        fittingVinyl = true;
        try
        {
            var z = S.Zoom;
            var area = BoundsOf(ScreenAt(at.X + PlayerSize.Width / 2, at.Y + PlayerSize.Height / 2));
            area.Offset(-at.X, -at.Y);
            area.Scale(1 / z, 1 / z);
            if (!placingDrag || S.Motion == MotionQuality.Off || !F.Dock.DeferDrop(area, Drawer, z))
                F.Dock.Fit(area, Drawer, z);
            var box = F.Dock.Bounds;
            Left = at.X + box.X * z;
            Top = at.Y + box.Y * z;
            Width = box.Width * z;
            Height = box.Height * z;
            if (Drawer.Dock != null) Drawer.Revision++;
            Reposition();
        }
        finally { fittingVinyl = false; }
    }

    VinylHover VinylPointerOver(bool routed)
    {
        if (!F.VinylMode || test || !Interaction.SampleHover) return routed;
        if (!routed && !F.Dock.Open) return false;
        if (!DesktopLayer.TryCursorPixels(out var cursor)) return false;

        // The host grows left/up and ActualWidth can still be from the
        // previous layout pass. Use the disc anchor, not that moving host.
        return F.VinylHoverAt(cursor, PlayerOrigin, DesktopScale, S.Zoom, routed);
    }

    bool AdvanceVinyl(double dt, VinylHover hover)
    {
        if (!F.VinylMode || fittingVinyl) return false;
        bool list = Drawer.Open || Drawer.Amount > 0;
        var interaction = Interaction;
        if (interaction.Phase == InteractionPhase.Inactive) return false;
        if (interaction.OwnsWindow) return drag is { Moving: true, HoldCard: false } && !list && F.Dock.Carry(dt, S.Motion == MotionQuality.Off);
        if (F.Dock.Aligning)
        {
            F.Dock.Align(Drawer, dt, S.Motion == MotionQuality.Off);
            if (!F.Dock.Aligning) ArrangeVinyl(PlayerOrigin);
        }
        if (F.Dock.Relocating)
        {
            bool off = S.Motion == MotionQuality.Off;
            if (F.Dock.Carry(dt, off) || !off && Drawer.Amount > 0) return true;
            F.Dock.FinishDrop(!list && hover.Over);
            ArrangeVinyl(PlayerOrigin);
            return true;
        }
        if (!list && F.Dock.WithdrawalStart > 0) F.Dock.ReturnFromList(false);
        // The list has its own animation. Running the disc hover underneath
        // it creates a second opening pulse and an unwanted reveal on close.
        bool hold = interaction.HoldingCard(F.Dock.Open);
        bool active = !list && F.Dock.Step(dt, activeMenu == null ? hover : default, hold, S.Motion == MotionQuality.Off);
        bool expanded = list || F.Dock.Open || F.Dock.Amount > 0;
        if (expanded != (F.Dock.Info != null) || list != (Drawer.Dock != null))
        {
            // On hover do not touch the HWND, wallpaper or layout. The
            // transparent part of the existing surface stays click-through.
            if (!list && Drawer.Dock == null && F.Dock.CardSlot != null)
                F.Dock.ShowCard(expanded);
            else ArrangeVinyl(PlayerOrigin);
            if (!expanded) { F.VolumeLife = 0; F.Hover = Drawer.Hover = -1; }
        }
        return active || F.Dock.Aligning;
    }

    internal void SetLayout(PlayerLayout layout)
    {
        if (!Enum.IsDefined(layout)) return;
        if (F.Down != -1 || drag != null || F.IsMouseCaptured) CancelPress();
        if (layout == PlayerLayout.HoverVinyl && F.Cd) ChangeMaterial(false);
        S.Layout = layout;
        if (Drawer.Open) ToggleLibrary();
        if (Drawer.Amount <= 0)
        {
            CollapseSize();
            ResizeLayout(layout);
        }
        Wake(); Save();
    }

    void ResizeLayout(PlayerLayout layout)
    {
        if (F.Layout == layout) return;
        ++gestureRevision;
        DropHover();
        var center = PlayerCenter;
        if (F.VinylMode) F.Dock.Reset(Drawer);
        F.Layout = layout;
        F.NoticeLife = 0; F.VolumeLife = 0;
        F.Hover = F.Down = -1;
        var size = PlayerSize;
        var p = DesktopGeometry.Place(BoundsOf(ScreenAt(center.X, center.Y)), size, new(center.X - size.Width / 2, center.Y - size.Height / 2), false);
        if (F.VinylMode) { ArrangeVinyl(p); return; }
        Width = size.Width;
        Height = size.Height;
        Left = p.X; Top = p.Y;
        Reposition();
    }

    void RestoreScreen()
    {
        if (!S.RememberPosition) { Home(); return; }
        var spot = S.Screen;
        if (spot == null || !double.IsFinite(spot.Horizontal) || !double.IsFinite(spot.Vertical)) return;
        var screen = Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == spot.Device);
        if (screen == null) { Home(); return; }
        var at = DesktopGeometry.Restore(spot, BoundsOf(screen), PlayerSize);
        PlacePlayer(at);
    }

    void DisplayChanged(object? sender, EventArgs e) => PostToUi(() =>
    {
        ++gestureRevision;
        if (drag != null || F.Down != -1) CancelPress();
        hostRecovery.Reset();
        RestoreScreen();
        F.Wallpaper = Disc.Wallpaper();
        Backdrop(); CheckHost(); Wake();
    });
    void PreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => PostToUi(() =>
    {
        if (S.FollowSystem && F.Dark != WindowsTheme.Dark)
        {
            F.Dark = WindowsTheme.Dark;
            preferences?.RefreshChoices();
        }
        if (e.Category == UserPreferenceCategory.Desktop) { F.Wallpaper = Disc.Wallpaper(); Backdrop(); }
        Wake();
    });
    void CheckVisibility()
    {
        if (closed || concealed || sessionLocked || suspended || test || drag != null) return;
        bool covered = false;
        if (S.SaveEnergy && !Drawer.Open && Drawer.Amount <= 0 && F.Dock.Info == null && !F.IsMouseOver && !F.IsMouseCaptured)
        {
            var hwnd = desktop?.Handle ?? new WindowInteropHelper(this).Handle;
            covered = DesktopLayer.Covered(hwnd, F.VinylMode ? F.Dock.Bounds : null);
        }
        if (occluded == covered) return;
        occluded = covered;
        if (covered) Frames.Stop();
        else { F.NoticeLife = 0; Wake(); }
    }
}
