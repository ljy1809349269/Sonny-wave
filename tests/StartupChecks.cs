using Microsoft.Win32;
using SonnyWave;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using App = SonnyWave.Program;

// Uses registry value types and actual WPF events, never the user's startup
// list, system settings window, current playback, or a visible player surface.
internal static class StartupChecks
{
    const string Name = "Sonny wave";
    const string Title = "开机自启动";
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }

    internal static async Task Run(Widget widget)
    {
        using var signal = new AutoResetEvent(false);
        App.NotifyExisting(["--startup"], signal);
        Check(!signal.WaitOne(0) && App.AtLogon(["--startup"]) && !App.AtLogon(["--startup","track"]) &&
            App.LaunchFiles(["--startup"]).Length == 0, "delayed logon cannot reveal an existing player or import a track");
        App.NotifyExisting([], signal);
        Check(signal.WaitOne(0) && App.LaunchFiles([typeof(Widget).Assembly.Location]).Length == 1,
            "manual open still signals the existing window and accepts files");

        widget.F.Shelf.Library.Queue = [
            new Song("One","Test","Fixture","1",Online:true,Cloud:true),
            new Song("Two","Test","Fixture","2",Online:true,Cloud:true)
        ];
        widget.S.QueueIndex = 1;
        widget.S.QueueTime = 14.5;
        await widget.Initialize([StartupEntry.Argument]);
        Check(widget.P.CurrentCloud?.Id == "2" && widget.P.Seconds == 14.5 && !widget.P.Playing &&
            widget.P.DeviceUsage.Opens == 0, "logon restores the selected track and time with no audio output");

        var root = @"Software\SonnyWave-StartupTest-" + Guid.NewGuid().ToString("N");
        var runKey = root + @"\Entry";
        var approvalKey = root + @"\Status";
        var app = Path.GetFullPath(Path.Combine(".check","本机 测试",Name + ".exe"));
        var command = "\"" + app + "\" --startup";
        var entry = new StartupEntry(app,runKey,approvalKey);
        var user = Registry.CurrentUser;
        using var existing = user.OpenSubKey(root);
        if (existing != null) throw new InvalidOperationException("startup fixture collision");
        using (user.CreateSubKey(root)) { }
        try
        {
            Check(entry.Read() == StartupState.Off && entry.Set(false) == StartupState.Off &&
                user.OpenSubKey(runKey) == null, "default off and off again leave no entry");
            using var run = user.CreateSubKey(runKey);
            using var status = user.CreateSubKey(approvalKey);
            run.SetValue("Unrelated", "preserve");
            Check(entry.Set(true) == StartupState.On && entry.Set(true) == StartupState.On &&
                run.GetValue(Name) as string == command && run.GetValueKind(Name) == RegistryValueKind.String &&
                run.ValueCount == 2, "quoted non-ASCII path and one idempotent logon command");
            run.SetValue(Name,command.ToUpperInvariant());
            Check(entry.Set(false) == StartupState.Off && run.GetValue(Name) == null &&
                run.GetValue("Unrelated") as string == "preserve", "case-insensitive ownership and unrelated value preserved");
            foreach (var value in new object[] { 42, new byte[12], command+" --more", command.Replace("本机","另一份") })
            {
                run.SetValue(Name,value);
                var kind = run.GetValueKind(Name);
                Check(entry.Read() == StartupState.Conflict && entry.Set(false) == StartupState.Conflict &&
                    entry.Set(true) == StartupState.Conflict && run.GetValueKind(Name) == kind &&
                    System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(run.GetValue(Name),value),
                    "same-name foreign value is never replaced or deleted");
            }
            run.SetValue(Name,command,RegistryValueKind.ExpandString);
            Check(entry.Set(false) == StartupState.Conflict && run.GetValueKind(Name) == RegistryValueKind.ExpandString,
                "non-owned expandable string preserved");
            run.DeleteValue(Name);
            var longPath = Path.Combine(Path.GetPathRoot(app)!, new string('a',130), new string('b',130),Name+".exe");
            Check(new StartupEntry(longPath,runKey,approvalKey).Set(true) == StartupState.PathTooLong &&
                run.GetValue(Name) == null, "overlong command not registered");
            bool invalid = false;
            try { _ = new StartupEntry(Path.ChangeExtension(app,"cmd"),runKey,approvalKey); }
            catch (ArgumentException) { invalid = true; }
            Check(invalid && run.GetValue(Name) == null, "a different executable cannot be registered");
            widget.Startup = entry;
            foreach (bool dark in new[] { false, true })
            {
                widget.F.Dark = dark;
                widget.S.Desktop = dark;
                CheckUi(widget, run, status, command, dark);
            }
            Check(!widget.P.Playing && !widget.IsVisible && widget.DesktopHandle == IntPtr.Zero &&
                run.ValueCount == 1 && status.ValueCount == 0, "no playback, real window or unrelated writes");
        }
        finally
        {
            widget.Startup = null;
            user.DeleteSubKey(approvalKey, false);
            user.DeleteSubKey(runKey, false);
            user.DeleteSubKey(root, false);
        }
        Check(user.OpenSubKey(root) == null,"isolated registry fixture removed");
    }

    static void CheckUi(Widget w, RegistryKey run, RegistryKey flags, string command, bool dark)
    {
        var center = new Widget.SettingsCenter(w);
        var win = center.Win;
        var content = (FrameworkElement)win.Content;
        string tone = dark ? "-dark" : "";
        void Layout(string? snapshot = null)
        {
            InteractionChecks.Render(content,(int)win.Width,(int)win.Height,snapshot);
            if (win.IsVisible || new WindowInteropHelper(win).Handle != IntPtr.Zero)
                throw new InvalidOperationException("unexpected visible dialog");
            if (snapshot != null)
            {
                UiChecks.Dialog(win,snapshot,small:true);
                UiChecks.Dialog(win,snapshot);
            }
        }
        CheckBox Switch() => QuietChecks.Walk<CheckBox>(content).Single(b => Equals(b.Content,Title));
        bool Text(string text) => QuietChecks.Walk<TextBlock>(content).Any(t => t.Text.Contains(text));
        MenuItem Menu(bool tray) => w.BuildMainMenu(tray,!tray).Items.OfType<MenuItem>().Single(i => Equals(i.Header,Title));
        static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
        try
        {
            center.Select(SettingsPage.General);
            Layout();
            var toggle = Switch();
            var initial = w.S.Desktop;
            Check(toggle.IsChecked == false && !Menu(true).IsChecked && Menu(false).InputGestureText == "已关闭",
                "settings and menus initially agree");
            ((IToggleProvider)new CheckBoxAutomationPeer(toggle)).Toggle();
            Layout("startup-on"+tone);
            Check(toggle.IsChecked == true && Menu(false).IsChecked && Menu(true).InputGestureText == "已开启" &&
                Text("已开启") && run.GetValue(Name) as string == command, "settings enable is visible in both menus");
            Click(Menu(true)); Layout();
            Check(Switch().IsChecked == false && run.GetValue(Name) == null, "hidden tray toggle refreshes settings");
            Click(Menu(false)); Layout();
            Check(Switch().IsChecked == true && Text("已开启"), "player menu updates open settings");
            center.Select(SettingsPage.Appearance);
            Click(Menu(true));
            center.Select(SettingsPage.General); Layout();
            Check(!Switch().IsChecked.GetValueOrDefault(), "reopened settings read the change made on another page");
            Click(Menu(false)); Layout();
            var stale = Menu(true);
            run.SetValue(Name, "foreign");
            Click(stale); Layout();
            Check(run.GetValue(Name) as string == "foreign" && Text("未覆盖"), "stale toggle respects changed ownership");
            run.SetValue(Name, command);
            foreach (byte code in new byte[] { 3,7,2,6,255 })
            {
                var bytes = new byte[12]; bytes[0] = code;
                flags.SetValue(Name,bytes);
                center.RefreshStartup();
                Layout(code == 3 ? "startup-system"+tone : null);
                var item = Menu(true);
                bool enabled = code is 2 or 6;
                Check(item.IsChecked == enabled && (enabled ? Switch().IsChecked == true :
                    Text(code == 255 ? "核对" : "已停用")) && ((byte[])flags.GetValue(Name)!).SequenceEqual(bytes),
                    "external startup state refreshed without changing Windows approval");
            }
            flags.SetValue(Name,new byte[] { 2 });
            center.RefreshStartup(); Layout();
            Check(Text("核对") && Menu(false).InputGestureText == "待核对", "unknown Windows format is not reported as enabled");
            var remove = QuietChecks.Walk<Button>(content).Single(b => Equals(b.Content,"移除启动项"));
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,remove)); Layout();
            Check(Switch().IsChecked == false && run.GetValue(Name) == null && flags.ValueCount == 1,
                "remove clears only this app's entry");
            flags.DeleteValue(Name);
            Check(w.S.Desktop == initial && w.P.CurrentCloud?.Id == "2" && w.P.Seconds == 14.5 && !w.P.Playing,
                "startup switches leave window mode and paused selection intact");
        }
        finally { win.Close(); }
    }
}
