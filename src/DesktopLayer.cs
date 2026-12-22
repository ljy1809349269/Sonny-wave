using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SonnyWave;

// Own a child of the desktop's icon host. Never alter Explorer's styles, icons
// or wallpaper windows. The playback and tray lifetime belongs to Widget.
internal sealed class DesktopLayer : IDisposable
{
    const int Child = 0x40000000, ClipSiblings = 0x04000000;
    const int NoParentNotify = 4, ToolWindow = 0x80;
    const uint NoActivate = 0x10, ShowWindow = 0x40, KeepOrder = 4, NoSize = 1;
    [StructLayout(LayoutKind.Sequential)]
    struct Pixel { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr parent, ref Pixel point);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel point);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr child);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int command);

    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pixel point);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);
    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { public int L, T, R, B; }
    internal static bool Covered(IntPtr hwnd, Rect? vinylBounds)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect) || rect.R <= rect.L) return false;
        if (vinylBounds is { } b)
        {
            // Idle vinyl now reserves transparent space beside the record.
            // Sampling that space would mistake a visible disc for a covered one.
            double sx = (rect.R - rect.L) / b.Width, sy = (rect.B - rect.T) / b.Height;
            rect.L -= (int)Round(b.Left * sx);
            rect.T -= (int)Round(b.Top * sy);
            rect.R = rect.L + (int)Round(VinylDock.Edge * sx);
            rect.B = rect.T + (int)Round(VinylDock.Edge * sy);
        }
        // Sample the disc and controls, away from the transparent corners and CD hole.
        // No screenshot, window title, process list or global hook is needed.
        foreach (var (x, y) in new[] { (.19, .46), (.29, .56), (.42, .27), (.57, .45), (.72, .61), (.84, .38), (.45, .72) })
        {
            var p = new Pixel { X = rect.L + (int)((rect.R - rect.L) * x), Y = rect.T + (int)((rect.B - rect.T) * y) };
            var hit = WindowFromPoint(p);
            if (hit == hwnd || hit == IntPtr.Zero) return false;
        }
        return true;
    }
    internal static double Scale => GetDpiForSystem() / 96d;
    // Only queried while this widget owns capture. WPF's button state can
    // describe an older queued message, while GetCursorPos is live.
    internal static bool PrimaryButtonDown =>
        GetAsyncKeyState(System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01) < 0;

    internal static bool TryCursorPixels(out Point point)
    {
        bool ok = GetCursorPos(out var p);
        point = new(p.X, p.Y);
        return ok;
    }

    // The shell timer validates the desktop host. While captured, reposition
    // our current surface only, without sizing it, activating it or reordering it.
    internal static bool Slide(DesktopLayer? layer, IntPtr window, Point pixels) =>
        MoveSurface(layer?.Handle ?? window, layer?.host ?? 0, pixels);

    internal static bool MoveSurface(IntPtr handle, IntPtr parent, Point pixels)
    {
        if (handle == 0) return false;
        var p = new Pixel { X = (int)pixels.X, Y = (int)pixels.Y };
        if (parent != 0 && !ScreenToClient(parent, ref p)) return false;
        return SetWindowPos(handle, 0, p.X, p.Y, 0, 0, NoSize | NoActivate | KeepOrder);
    }

    internal static IntPtr FindHost()
    {
        var shell = GetShellWindow();
        if (shell == 0) return 0;
        GetWindowThreadProcessId(shell, out var pid);
        if (HasIcons(shell)) return shell;
        for (IntPtr w = 0; (w = FindWindowEx(0, w, "WorkerW", null)) != 0;)
        {
            if (!IsWindowVisible(w)) continue;
            GetWindowThreadProcessId(w, out var owner);
            if (owner == pid && HasIcons(w)) return w;
        }
        return 0;
    }
    static bool HasIcons(IntPtr host) => FindWindowEx(host, 0, "SHELLDLL_DefView", null) != 0;
    readonly HwndSource source;
    readonly IntPtr host;
    public IntPtr Handle => source.IsDisposed ? 0 : source.Handle;
    public bool Valid => Handle != 0 && IsWindow(Handle) && GetParent(Handle) == host && IsWindowVisible(host) && HasIcons(host);

    public DesktopLayer(IntPtr parent, HwndSourceHook hitTest)
    {
        host = parent;
        var spec = new HwndSourceParameters("Sonny wave • Desktop", 1, 1)
        {
            ParentWindow = host,
            WindowStyle = Child | ClipSiblings,
            ExtendedWindowStyle = NoParentNotify | ToolWindow,
            UsesPerPixelTransparency = true
        };
        source = new HwndSource(spec);
        try
        {
            if (!source.UsesPerPixelOpacity || !Valid) throw new InvalidOperationException("Desktop compositor unavailable");
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            source.AddHook(hitTest);
            source.SizeToContent = SizeToContent.Manual;
        }
        catch { Dispose(); throw; }
    }

    // Probe transparency and positioning first. Do not detach the live
    // player from the fallback window until this surface is ready.
    internal void Mount(Face face) => source.RootVisual = face;

    public bool Place(double left, double top, double width, double height, bool show = false)
    {
        if (!Valid) return false;
        var scale = Scale;
        var origin = new Pixel { X = (int)Round(left * scale), Y = (int)Round(top * scale) };
        if (!ScreenToClient(host, ref origin)) return false;
        return SetWindowPos(Handle, 0, origin.X, origin.Y, (int)Round(width * scale), (int)Round(height * scale),
            NoActivate | (show ? ShowWindow : KeepOrder));
    }
    public bool BehindIcons()
    {
        var icons = FindWindowEx(host, 0, "SHELLDLL_DefView", null);
        for (IntPtr sibling = GetWindow(Handle, 3); sibling != 0; sibling = GetWindow(sibling, 3))
            if (sibling == icons) return true;
        return false;
    }

    public void Dispose()
    {
        if (source.IsDisposed) return;
        source.RootVisual = null;
        source.Dispose();
    }
}
