using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SonnyWave;

internal static class DesktopChecks
{
    [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pt point);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool EnumWindows(Enumerate cb, IntPtr data);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam);
    delegate bool Enumerate(IntPtr hwnd, IntPtr data);
    static List<IntPtr> Visible()
    {
        var windows = new List<IntPtr>();
        EnumWindows((h, _) => { if (IsWindowVisible(h) && !IsIconic(h)) windows.Add(h); return true; }, 0);
        return windows;
    }
    public static int Cover()
    {
        var app = new Application();
        var win = new Window { Title = "Sonny wave · 桌面层测试", Left = 465, Top = 185, Width = 526, Height = 305, Background = Brushes.SteelBlue };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        timer.Tick += (_, _) => win.Close();
        timer.Start();
        return app.Run(win);
    }
    static void ShowDesktop()
    {
        keybd_event(0x5b, 91, 1, 0);
        System.Threading.Thread.Sleep(45);
        keybd_event(0x44, 32, 0, 0);
        System.Threading.Thread.Sleep(55);
        keybd_event(0x44, 32, 2, 0);
        System.Threading.Thread.Sleep(45);
        keybd_event(0x5b, 91, 3, 0);
    }
    static void Check(bool pass, string name)
    {
        Console.WriteLine((pass ? "OK " : "FAILED ") + name);
        if (!pass) throw new InvalidOperationException(name);
    }
    public static int Run(bool panelOnly = false, Func<Widget, Task>? check = null)
    {
        int result = 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var widget = new Widget(true) { Left = 500, Top = 220 };
        app.MainWindow = widget;
        app.Startup += async (_, _) =>
        {
            try { if (check != null) await check(widget); else if (panelOnly) await ImportChecks.Panel(widget); else await Exercise(widget); }
            catch (Exception ex) { Console.WriteLine(ex); result = 1; }
            finally { widget.Close(); app.Shutdown(); }
        };
        app.Run();
        return result;
    }
    internal static async Task Displays(Widget w)
    {
        w.StartWidget();
        var displays = System.Windows.Forms.Screen.AllScreens;
        Console.WriteLine($"Testing {displays.Length} real screen(s)");
        foreach (var display in displays)
        {
            var bounds = display.WorkingArea;
            double scale = DesktopLayer.Scale;
            Console.WriteLine($"primary={display.Primary} resolution={display.Bounds.Width}x{display.Bounds.Height} system scale={scale}");
            w.Left = (bounds.Left + 140) / scale;
            w.Top = (bounds.Bottom - 50) / scale - w.Height;
            w.SetLayout(PlayerLayout.Mini);
            w.SetLayout(PlayerLayout.Full);
            await Task.Delay(360);
            Point before = w.F.PointToScreen(new Point(125, 120));
            Check(bounds.Contains((int)before.X, (int)before.Y), "on selected physical monitor");
            w.ToggleLibrary(); await Task.Delay(730);
            var shelf = w.F.Shelf;
            Point after = w.F.PointToScreen(new Point(125, 120 + shelf.Offset * w.F.ActualWidth / 570));
            Check(shelf.Offset > 0 && shelf.Amount == 1 && (after - before).Length < 2, "open above without physical anchor shift");
            var tl = w.F.PointToScreen(new Point(0, 0));
            var br = w.F.PointToScreen(new Point(w.F.ActualWidth, w.F.ActualHeight));
            Check(tl.X >= bounds.Left - 1 && tl.Y >= bounds.Top - 1 && br.X <= bounds.Right + 1 && br.Y <= bounds.Bottom + 1,
                "five-row drawer fits working area");
            w.ToggleLibrary(); await Task.Delay(720);
            var end = w.F.PointToScreen(new Point(125, 120));
            Check((end - before).Length < 2 && !w.Frames.Running, "collapse and release renderer");
        }
    }

    internal static async Task Shell(Widget w)
    {
        IntPtr focus = GetForegroundWindow();
        w.StartWidget();
        await Task.Delay(480);
        var h = w.DesktopHandle;
        Console.WriteLine($"host {DesktopLayer.FindHost()} child {h} size {w.F.ActualWidth}x{w.F.ActualHeight}");
        Check(h != 0 && GetParent(h) == DesktopLayer.FindHost() && (GetWindowLong(h, -16) & 0x40000000) != 0, "real shell child");
        Check((GetWindowLong(h, -20) & 8) == 0 && IsWindowVisible(h), "visible and not topmost");
        Check(GetForegroundWindow() == focus, "does not steal foreground");
        Check(w.F.ActualWidth > 300 && w.F.ActualHeight > 150, "layout");
        w.Conceal(); await Task.Delay(150);
        Check(!IsWindowVisible(h) && !w.Frames.Running, "hide releases render subscription");
        w.Reveal(); await Task.Delay(300);
        Check(w.DesktopHandle != 0 && GetParent(w.DesktopHandle) == DesktopLayer.FindHost(), "reattach");
        w.SetDesktop(false); await Task.Delay(250);
        Check(w.IsVisible && w.DesktopHandle == 0, "floating");
        w.SetDesktop(true); await Task.Delay(420);
        h = w.DesktopHandle;
        Check(h != 0 && !w.IsVisible && GetParent(h) == DesktopLayer.FindHost(), "return to desktop");
    }
    static async Task Exercise(Widget w)
    {
        IntPtr focus = GetForegroundWindow();
        await Shell(w);
        var h = w.DesktopHandle;
        Pt At(double x, double y)
        {
            var point = w.F.PointToScreen(new Point(x, y));
            return new Pt { X = (int)point.X, Y = (int)point.Y };
        }
        var disc = At(115, 116);
        var outside = At(2, 2);
        using var cover = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--cover") { UseShellExecute = false, CreateNoWindow = true })!;
        IntPtr overlay = 0;
        for (int i = 0; i < 40 && overlay == 0; i++) { await Task.Delay(100); cover.Refresh(); overlay = cover.MainWindowHandle; }
        Check(overlay != 0, "independent test window");
        SetForegroundWindow(overlay);
        await Task.Delay(400);
        var before = Visible();
        bool switched = false;
        try
        {
            Check(WindowFromPoint(disc) == overlay, "ordinary window covers widget");
            foreach (int key in new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c, 0x44 }) Check(GetAsyncKeyState(key) >= 0, "shortcut key up " + key);
            Console.WriteLine($"Before: widget {h} overlay {overlay} fg {GetForegroundWindow()}");
            ShowDesktop(); switched = true;
            await Task.Delay(850);
            Console.WriteLine($"fg={GetForegroundWindow()} hit={WindowFromPoint(disc)} corner={WindowFromPoint(outside)} coverMinimized={IsIconic(overlay)}");
            Check(IsWindowVisible(h) && !IsIconic(h) && WindowFromPoint(disc) == h, "Win+D exposes widget");
            Check(IsIconic(overlay), "cover minimized by Win+D");
            Check(WindowFromPoint(outside) != h, "transparent corner pass-through");
            Check(WindowFromPoint(At(w.F.ButtonX(1) * .8, w.F.ButtonY * .8)) == h, "play control reachable");
            w.Switch(); w.Theme(); await Task.Delay(820);
            Check(w.F.Motion.Mode == 1 && w.F.Motion.Theme == 1 && WindowFromPoint(disc) == h, "disc / theme transition on desktop");
        }
        finally
        {
            if (switched) { ShowDesktop(); await Task.Delay(1100); }
            if (switched && IsIconic(overlay))
            {
                Console.WriteLine("WARN second Win+D did not automatically restore cover. Testing explicit restore.");
                ShowWindowAsync(overlay, 9);
                await Task.Delay(450);
            }
            bool covered = WindowFromPoint(disc) == overlay;
            Console.WriteLine($"restored fg={GetForegroundWindow()} hit={WindowFromPoint(disc)} minimized={IsIconic(overlay)}");
            if (switched) foreach (var window in before)
                    if (window != overlay && IsWindow(window) && IsIconic(window)) ShowWindowAsync(window, 9);
            PostMessage(overlay, 0x10, 0, 0);
            await Task.Delay(400);
            if (IsWindow(focus)) SetForegroundWindow(focus);
            if (switched) Check(covered, "restored normal window covers widget");
        }
    }
}
