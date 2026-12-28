using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace SonnyWave;

internal sealed partial class Widget : Window
{
    internal readonly Player P;
    internal readonly Face F;
    internal Settings S { get; private set; }
    SettingsViewModel options;
    readonly EventLog events;
    internal readonly SessionDiagnostics Diagnostics = new();
    internal void ConfigureDiagnostics(bool enabled)
    {
        S.DiagnosticsEnabled = enabled;
        Diagnostics.SetEnabled(enabled);
        Frames.MeasureAnimation = enabled ? Diagnostics.OnFrame : null;
        Diagnostics.SampleResources();
    }
    readonly bool transient, freshInstall;
    readonly SettingsStore settingsStore;
    readonly LibraryStore libraryStore;
    readonly Forms.NotifyIcon? tray;
    readonly bool test;
    readonly DispatcherTimer monitor = new() { Interval = TimeSpan.FromMilliseconds(650) };
    readonly DispatcherTimer gestureSave = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer persist = new() { Interval = TimeSpan.FromSeconds(12) };
    bool closed;
    internal readonly FrameScheduler Frames;
    DesktopLayer? desktop;
    internal IntPtr DesktopHandle => desktop?.Handle ?? 0;
    bool shown => desktop != null || IsVisible;
    bool concealed, initialized, servicesStarted;
    readonly DesktopRecovery hostRecovery = new();
    readonly DispatcherTimer shellCheck = new() { Interval = TimeSpan.FromSeconds(2) };
    public Widget(bool testing = false, string? fixture = null, ITrackProvider? fixtureTracks = null)
    {
        test = testing;
        if (!testing && Environment.ProcessPath is { } path)
        {
            try { Startup = new StartupEntry(path); }
            catch (ArgumentException) { /* Renamed or hosted executable. */ }
        }
        transient = testing && fixture == null;
        Frames = new FrameScheduler(Frame);
        P = new Player(action => { if (!closed) Dispatcher.BeginInvoke(action); }, testing ? fixtureTracks : null);
        storage = new AppStorage(testing ? fixture ?? Path.GetFullPath(Path.Combine(".check", "widget-fixture")) : AppStorage.Home);
        events = new EventLog(storage.Root);
        if (!testing) MusicSources.Shared.NetEase.Covers.Disk = storage.CoverFiles;
        freshInstall = !test && !new[] { "settings.json", "settings.json.bak", "library.json", "library.db", "Recovery/library.migrated" }
            .Any(name => File.Exists(Path.Combine(storage.Root, name)));
        settingsStore = new SettingsStore(storage.Root);
        libraryStore = new LibraryStore(storage.Root);
        S = transient ? new Settings() : settingsStore.Load();
        ConfigureDiagnostics(S.DiagnosticsEnabled);
        if (settingsStore.ReadOnly) events.Record(AppEvent.SettingsReadOnly);
        if (!testing)
        {
            qqSite = new QQSite(this, storage.Web, () => S.RememberQQ,
                remember => { if (!closed) { S.RememberQQ = remember; Save(); } });
            ConfigureQQ(qqSite);
        }
        if (S.FollowSystem) S.Dark = WindowsTheme.Dark;
        F = new Face(P) { Cd = S.Cd, Dark = S.Dark, AllowDrop = true, TintFromArt = S.TintFromArt,
            OpacityPreference = S.GlassOpacity, Quality = S.Motion, Layout = S.Layout };
        Frames.Quality(S.Motion);
        LoadLibrary();
        Drawer.Positions = S.ScrollPositions;
        Drawer.RestoreScroll();
        Title = "Sonny wave"; Content = F;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; ShowInTaskbar = false; Topmost = !S.Desktop && S.Pinned; ShowActivated = false;
        S.Zoom = Clamp(S.Zoom, Settings.MinZoom, Settings.MaxZoom); Width = F.DesignWidth * S.Zoom; Height = F.DesignHeight * S.Zoom;
        Left = S.Left; Top = S.Top;
        if (!double.IsFinite(Left) || !double.IsFinite(Top) || Left + Width < SystemParameters.VirtualScreenLeft + 65 || Top + Height < SystemParameters.VirtualScreenTop + 40 || Left > SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 65 || Top > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40) Home();
        RestoreScreen();
        if (F.VinylMode && F.Dock.CardSlot == null) ArrangeVinyl(PlayerOrigin);
        F.Motion.Snap(S.Cd, S.Dark);
        options = new SettingsViewModel(S, P);
        options.Restore();
        P.PauseOnReturn = S.PauseLinkedOnReturn;
        F.Player.Update(P);
        F.VolumeLevel = CurrentLevel;
        F.RequestPlay = () => _ = P.Toggle();
        System.Windows.Automation.AutomationProperties.SetLiveSetting(F, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetHelpText(F, "空格播放或暂停，左右切歌，L 音乐库，Q 队列，Ctrl 加逗号打开设置。");
        AnnouncePlayer();
        P.Feedback = Hint; P.Changed = Sync;
        if (!testing) P.RequestAccess = RequestCurrentSong;
        if (!testing)
        {
            tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "Sonny wave", Visible = true };
            tray.MouseClick += (_, e) => Dispatcher.InvokeAsync(() =>
            {
                if (e.Button == Forms.MouseButtons.Right) ShowMenu(true);
                else if (shown) Conceal(); else Reveal();
            });
        }
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(HitTest);
        Loaded += (_, _) => { if (testing) { F.Wallpaper = Disc.Wallpaper(); Backdrop(); } };
        shellCheck.Tick += (_, _) =>
        {
            mediaButtons?.RetryIfNeeded();
            CheckHost(); CheckVisibility(); Diagnostics.SampleResources();
            if (shown && Drawer.Open && P.Access.Hearts.Due) _ = RefreshHearts();
        };
        LocationChanged += (_, _) => { if (drag == null && !fittingVinyl) Backdrop(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Wake(); };
        gestureSave.Tick += (_, _) =>
        {
            if (drag != null) return;
            gestureSave.Stop();
            Save();
        };
        monitor.Tick += (_, _) => { MonitorMedia(); };
        autoUpdate.Tick += (_, _) => _ = SyncLists(false);
        accountCheck.Tick += (_, _) => CheckAccount();
        persist.Tick += (_, _) => { if (!P.Linked && P.Playing) { if (drag == null) Save(); P.PrepareNext(); } };
        Closing += (_, args) => { if (restoringSnapshot) args.Cancel = true; };
        Closed += (_, _) =>
        {
            closed = true;
            mediaButtons?.Dispose();
            if (activeMenu != null) activeMenu.IsOpen = false;
            if (!test) RuntimeStop();
            autoUpdate.Stop(); accountCheck.Stop(); gestureSave.Stop(); shellCheck.Stop(); persist.Stop(); monitor.Stop();
            mixerLife.Cancel(); mixerLife.Dispose();
            lifetime.Cancel();
            P.Access.Hearts.Bind(null);
            P.Access.Session?.Dispose();
            Save();
            if (drag != null) CommitWindowDrag();
            Detach();
            Frames.Dispose();
            tray?.Dispose(); P.Dispose();
            try { writer?.Finish().GetAwaiter().GetResult(); backupJob?.GetAwaiter().GetResult(); }
            catch (Exception) { events.Record(AppEvent.LibraryWriteFailed); }
        };
        F.MouseEnter += (_, _) =>
        {
            occluded = false;
            if (F.VinylMode) Frames.Transition = true;
            if (F.Layout == PlayerLayout.Disc) Frames.Feedback = true;
            Wake();
        };
        Deactivated += (_, _) => { if (Drawer.CancelConfirmation()) Wake(); };
        F.MouseMove += MoveOver; F.MouseLeftButtonDown += Press; F.MouseLeftButtonUp += Lift;
        F.MouseLeave += (_, _) =>
        {
            if (F.VinylMode) Frames.Transition = true;
            if (F.Layout == PlayerLayout.Disc || (uint)F.Hover < F.Heat.Length) Frames.Feedback = true;
            if (drag is not { Held: true }) DropHover();
            if (!F.IsMouseCaptured && F.Down != UiKey.Outside) CancelPress();
            Wake();
        };
        F.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var key = Hit(Local(e));
            if (!Drawer.Catalog && key >= UiKey.FirstRow) SongMenu(UiKey.Index(key));
            else ShowMenu();
        };
        F.MouseWheel += Wheel; F.KeyDown += Hotkey;
        F.DragOver += (_, e) => { e.Effects = (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText)) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        F.LostMouseCapture += (_, _) =>
        {
            if (F.Down == UiKey.Outside && drag is not { Held: true }) return;
            Diagnostics.CaptureInterrupted();
            CancelPress();
        };
        F.Drop += async (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] items) await Import(items); else if (e.Data.GetData(DataFormats.UnicodeText) is string text) ShowImport(text); };
    }
    internal void StartWidget()
    {
        if (initialized) return;
        initialized = true;
        new WindowInteropHelper(this).EnsureHandle();
        F.Wallpaper = Disc.Wallpaper();
        Present();
        shellCheck.Start();
        if (!test) _ = Initialize();
    }

    void Detach()
    {
        var old = desktop;
        desktop = null;
        old?.Dispose();
    }
    void Present()
    {
        if (closed || concealed || !initialized) return;
        bool alreadyVisible = IsVisible;
        if (S.Desktop)
        {
            var host = DesktopLayer.FindHost();
            if (hostRecovery.Ready(host, Environment.TickCount64))
            {
                try
                {
                    desktop = new DesktopLayer(host, HitTest);
                    if (!desktop.Place(Left, Top, Width, Height)) throw new InvalidOperationException("Cannot position desktop widget");
                    Content = null;
                    desktop.Mount(F);
                    if (!desktop.Place(Left, Top, Width, Height, true)) throw new InvalidOperationException("Cannot show desktop widget");
                    if (IsVisible) Hide();
                    Topmost = false;
                    hostRecovery.Reset();
                    if (!test) events.Record(AppEvent.DesktopAttached);
                    Backdrop(); Wake(); return;
                }
                catch (Exception)
                {
                    if (!test) events.Record(AppEvent.DesktopUnavailable);
                    hostRecovery.Failed(host, Environment.TickCount64);
                    Detach();
                }
            }
        }
        if (Content != F) Content = F;
        Topmost = !S.Desktop && S.Pinned;
        if (!IsVisible) Show();
        Backdrop(); Wake();
        if (S.Desktop && !alreadyVisible) Hint("桌面暂不可用 · 将自动重连");
    }

    internal void CheckHost()
    {
        if (closed || concealed || !initialized || suspended || sessionLocked || !S.Desktop || drag != null ||
            F.IsMouseCaptured || F.Down >= 0 || activeMenu != null) return;
        if (desktop?.Valid == true && (!desktop.BehindIcons() || desktop.Place(Left, Top, Width, Height, true))) return;
        if (desktop != null) { Detach(); Present(); return; }
        var host = DesktopLayer.FindHost();
        if (host == 0) hostRecovery.Reset();
        else if (hostRecovery.Ready(host, Environment.TickCount64)) Present();
    }
    internal void SetDesktop(bool enabled)
    {
        if (S.Desktop == enabled) return;
        if (drag != null) CancelPress();
        Detach();
        hostRecovery.Reset();
        S.Desktop = enabled; Topmost = false; S.Pinned = false;
        Present(); Save();
    }
    internal void Conceal()
    {
        Drawer.CancelConfirmation();
        if (activeMenu != null) activeMenu.IsOpen = false;
        if (drag != null || F.Down != -1) CancelPress();
        Frames.Stop();
        concealed = true;
        Detach(); Hide();
    }
    internal async Task Initialize(string[]? arguments = null)
    {
        if (servicesStarted) return;
        servicesStarted = true;
        arguments ??= Environment.GetCommandLineArgs()[1..];
        bool interrupted = !test && events.Interrupted();
        if (!test) RuntimeStart();
        UpdateTimers();
        _ = MaintainCache();
        if (!test && S.AutoSync)
        {
            autoUpdate.Start();
            _ = Dispatcher.InvokeAsync(() => _ = SyncLists(false), DispatcherPriority.ApplicationIdle);
        }
        if (arguments.Contains("--settings")) _ = Dispatcher.InvokeAsync(() => ShowPreferences(playbackTab: true));
        checkMemberAudio = arguments.Contains("--netease-login");
        if (checkMemberAudio || (S.CanRestoreNetEase && !settingsStore.ReadOnly)) _ = Dispatcher.InvokeAsync(() => ShowAccount(!checkMemberAudio));
        if (!test && Drawer.Library.Local.Count == 0 && P.Files.Count > 0) _ = IndexFiles(P.Files.ToArray());
        var files = Program.LaunchFiles(arguments);
        restoringLink = S.Linked;
        if (files.Length > 0) await Import(files);
        else
        {
            var version = connection.Generation;
            if (!RestoreSelection())
            {
                if (P.Files.Count > 0 || S.Time > 0) await P.Open(P.Index, false, S.Time);
                else if (!restoringLink) Hint("双击唱片打开音乐 · 右键切换外观", 4.5);
            }
            if (!closed && restoringLink && version == connection.Generation) SelectMode(true, true);
        }
        restoringLink = false;
        if (libraryReadOnly) Hint("音乐库只读 · 原数据已保留", 6);
        else if (settingsStore.ReadOnly) Hint("设置只读 · 原文件已保留", 6);
        else if (interrupted) Hint("已恢复上次进度 · 点击播放继续", 5);
        else if (libraryStore.Reconciled) Hint("已合并最近播放 · 原件已备份", 5);
        else if (storage.LocationMessage.Length > 0 && !freshInstall) Hint(storage.LocationMessage, 7);
        else if (!closed && freshInstall && !S.Guided && arguments.Length == 0) ShowGuide();
    }
    internal void Home()
    {
        if (drag != null) CancelPress();
        var area = SystemParameters.WorkArea;
        PlacePlayer(DesktopGeometry.Place(area, PlayerSize, new(area.Right - PlayerSize.Width - 22, area.Top + 30), false));
    }
    void Reposition()
    {
        desktop?.Place(Left, Top, Width, Height);
        Backdrop();
    }
    internal void Reveal()
    {
        concealed = occluded = false;
        if (!shown) Present();
        if (desktop == null) Activate();
        Wake();
    }
    IntPtr HitTest(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == 0x0319 && mediaButtons?.AppCommand(lp) == true) { handled = true; return 1; }
        if (desktop != null && msg == 0x7B) { handled = true; return 0; }
        if (msg == 0x84 && F.IsLoaded && !F.IsMouseCaptured && F.ActualWidth > 0)
        {
            var local = F.PointFromScreen(new Point((short)(long)lp, (short)((long)lp >> 16)));
            if (!F.ContainsSurface(local)) { handled = true; return new IntPtr(-1); }
        }
        return IntPtr.Zero;
    }
    void Backdrop()
    {
        if (F.Wallpaper == null) return;
        var bounds = BoundsOf(CurrentDisplay, full: true);
        var origin = PlayerOrigin;
        F.WallpaperRect = new Rect((bounds.Left - origin.X) / S.Zoom, (bounds.Top - origin.Y) / S.Zoom, bounds.Width / S.Zoom, bounds.Height / S.Zoom);
        F.InvalidateVisual();
    }
    void CaptureSettings()
    {
        var screen = CurrentDisplay;
        S.Screen = S.RememberPosition ? DesktopGeometry.Remember(screen.DeviceName, BoundsOf(screen), PlayerSize, PlayerOrigin) : null;
        options.Capture(S.RememberPosition ? PlayerOrigin.X : double.NaN, S.RememberPosition ? PlayerOrigin.Y : double.NaN,
            F.Cd, F.Dark, Topmost, connection.ManualOther);
    }

    void SaveAfterGesture()
    {
        if (transient || closed) return;
        // Avoid forcing a disk flush inside the render or pointer-up callback.
        // Closing the widget still synchronously captures the latest position.
        gestureSave.Stop();
        gestureSave.Start();
    }

    internal void Save()
    {
        if (transient || settingsStore.ReadOnly || libraryReadOnly || restoringSnapshot) return;
        Drawer.Remember();
        CaptureSettings();
        if (!settingsStore.Save(S))
        {
            events.Record(AppEvent.SettingsWriteFailed);
            if (!closed) Hint("设置未保存 · 原文件已保留", 4);
        }
    }
    internal void Hint(string message, double seconds = 2)
    {
        F.Notice = message.Replace("\r", " ").Replace("\n", " "); F.NoticeLife = seconds; Wake();
    }
    void Hint(string message) => Hint(message, 2.4);
    void UpdateTimers()
    {
        if (!servicesStarted || closed) return;
        monitor.IsEnabled = P.Linked;
        persist.IsEnabled = !P.Linked && P.Playing;
    }

    void AnnouncePlayer()
    {
        if (Drawer.Open && Drawer.KeyboardRow >= 0) return;
        F.Announce($"{P.Title}  {P.Artist}  {P.SourceLabel}  {(P.Playing ? "正在播放" : P.Busy ? "正在加载" : "已暂停")}");
    }
    TransportState previousState;
    internal void Sync()
    {
        if (closed) return;
        mediaButtons?.Refresh();
        UpdateTimers();
        var state = P.Status.State;
        if (state != previousState && state == TransportState.Failed)
        {
            Diagnostics.PlaybackFailed();
            events.Record(AppEvent.PlaybackFailed);
        }
        previousState = state;
        if (!P.Linked && S.Linked && !restoringLink) { connection.Restart(); Save(); }
        F.VolumeLevel = CurrentLevel; LinkUI?.Invoke();
        QueueChanged();
        RememberSong(); F.Player.Update(P); F.UpdateArt(); AnnouncePlayer(); Wake();
    }
    internal void Wake()
    {
        if (closed || !shown || sessionLocked || suspended) return;
        if (occluded && S.SaveEnergy && !Drawer.Open && !F.IsMouseOver) return;
        Frames.Quality(S.Motion);
        F.Quality = S.Motion;
        F.InvalidateVisual();
        Frames.Wake();
    }
    bool Frame(double dt)
    {
        if (closed || !shown || sessionLocked || suspended) return false;
        bool carrying = AdvanceWindowDrag(dt);
        F.Player.Sample(P);
        bool off = S.Motion == MotionQuality.Off;
        var oldGeometry=(F.Motion.Mode,Drawer.Amount,Drawer.Scroll,F.Dock.Amount,F.Controls,F.Dock.Info,Drawer.Dock);
        if (off) F.Motion.Static(F.Cd, F.Dark, F.Player.Playing, F.Player.Progress);
        else F.Motion.Step(dt, loadingDisc is { IsCompleted: false } ? F.Motion.Mode >= .5 : F.Cd, F.Dark, F.Player.Playing, P.Bands, F.Player.Progress);
        bool active = AdvancePanels(dt, VinylPointerOver(F.IsMouseOver)) || F.NoticeLife > 0 || carrying;
        active |= F.AdvanceDetails(dt);
        // Animation and row easing can move a different command beneath a
        // stationary pointer. Use only pointer coordinates inside this widget.
        if (!test && !carrying && F.IsMouseOver && !F.IsMouseCaptured && activeMenu==null &&
            oldGeometry!=(F.Motion.Mode,Drawer.Amount,Drawer.Scroll,F.Dock.Amount,F.Controls,F.Dock.Info,Drawer.Dock))
            UpdateHover(F.DesignPoint(Mouse.GetPosition(F)));
        RefreshThumbnails();
        if (F.VolumeLife > 0 && F.Down != UiKey.Gain && F.Hover is not (UiKey.Speaker or UiKey.Gain))
        {
            F.VolumeLife = Max(0, F.VolumeLife - dt); active = true;
        }
        F.NoticeLife = Max(0, F.NoticeLife - dt);
        Drawer.Feedback = F.NoticeLife > 0 && Drawer.Open && Drawer.Dock != null ? F.Notice : "";
        Frames.Feedback = F.AdvanceFeedback(dt, off) || F.Controls is > 0 and < 1;
        active |= Frames.Feedback;
        F.InvalidateVisual();
        return shown && (active || !off && F.Motion.Active || F.Player.Playing);
    }
    internal bool AdvancePanels(double dt, VinylHover hover)
    {
        bool active = false;
        if (F.VinylMode && !F.Dock.Relocating && !Drawer.Open && (F.Dock.ReturnPending || Drawer.Amount == 1))
        {
            bool returnToCard = hover.Over && activeMenu == null && S.Layout == PlayerLayout.HoverVinyl;
            if (returnToCard && !test)
                returnToCard = F.OverRestingTarget(F.DesignPoint(Mouse.GetPosition(F)));
            F.Dock.ReturnFromList(returnToCard, Drawer.Amount);
        }
        if (S.Motion == MotionQuality.Off) Drawer.Settle();
        else active = Drawer.Step(dt, F.VinylMode && F.Dock.Relocating);
        bool vinyl = AdvanceVinyl(dt, hover);
        bool lifting = F.AdvanceLift(dt, drag is { Held: true, Moving: true }, S.Motion == MotionQuality.Off);
        active |= vinyl || lifting;
        Frames.Transition = lifting || vinyl || Drawer.Amount is > 0 and < 1 || Drawer.Scroll != Drawer.Target ||
            S.Motion != MotionQuality.Off && F.Motion.Transitioning;
        if (drag == null && !Drawer.Open && Drawer.Amount == 0) CollapseSize();
        if (Diagnostics.Enabled)
            Diagnostics.Observe(Interaction.Phase, F.Dock.Open, new Rect(Left, Top, Width, Height), System.Diagnostics.Stopwatch.GetTimestamp());
        return active;
    }
    Task<BitmapSource>? loadingDisc;
    internal void Switch()
    {
        if (S.Layout == PlayerLayout.HoverVinyl) SetLayout(PlayerLayout.Disc);
        ChangeMaterial(!F.Cd);
        Save();
    }
    void ChangeMaterial(bool cd)
    {
        F.Cd = cd;
        F.NoticeLife = 0;
        loadingDisc = Disc.Prepare(F.Cd);
        _ = FinishMaterial(loadingDisc);
    }
    async Task FinishMaterial(Task<BitmapSource> task)
    {
        try { await task; }
        catch
        {
            if (loadingDisc == task && !closed)
            {
                F.Cd = !F.Cd;
                if (F.Cd && S.Layout == PlayerLayout.HoverVinyl) SetLayout(PlayerLayout.Disc);
                Hint("唱片载入失败");
            }
        }
        if (loadingDisc == task && !closed) { loadingDisc = null; Wake(); }
    }
    internal void Theme() { S.FollowSystem = false; F.Dark = !F.Dark; F.NoticeLife = 0; Wake(); Save(); }
    internal void Zoom(double factor)
    {
        if (drag != null) CancelPress();
        if (F.VinylMode)
        {
            var area = BoundsOf(CurrentDisplay);
            var center = PlayerCenter;
            S.Zoom = Clamp(factor, Settings.MinZoom, Settings.MaxZoom);
            var at = center - new Vector(PlayerSize.Width / 2, PlayerSize.Height / 2);
            PlacePlayer(DesktopGeometry.Place(area, PlayerSize, at, false));
            SaveAfterGesture();
            return;
        }
        var display = BoundsOf(CurrentDisplay);
        var right = Left + Width;
        var top = PlayerOrigin.Y;
        var max = Max(Settings.MinZoom, Min(Settings.MaxZoom, Min(display.Width / F.DesignWidth, display.Height / F.DesignHeight)));
        S.Zoom = Clamp(factor, Settings.MinZoom, max);
        Width = F.DesignWidth * S.Zoom;
        var origin = DesktopGeometry.Place(display, PlayerSize, new Point(right - Width, top), false);
        Left = origin.X;
        if (Drawer.Open || Drawer.Amount > 0) ArrangeDrawer(origin.Y);
        else { Height = F.DesignHeight * S.Zoom; Top = origin.Y; Reposition(); }
        SaveAfterGesture();
    }
    void Pick()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "打开本地音乐",
            Multiselect = true,
            Filter = "音频文件|" + string.Join(";", LocalMusic.Formats.Select(f => "*" + f))
        };
        if (dlg.ShowDialog(this) == true) _ = Import(dlg.FileNames);
    }
    void Folder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "播放音乐文件夹" };
        if (dlg.ShowDialog(this) == true) _ = Import([dlg.FolderName]);
    }
    int importRevision;
    internal async Task Import(string[] paths)
    {
        try
        {
            var job = ++importRevision;
            var list = await Task.Run(() =>
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
                return paths.SelectMany(f => Directory.Exists(f) ? Directory.EnumerateFiles(f, "*", opt).OrderBy(x => x) : new[] { f }.AsEnumerable())
                    .Where(f => File.Exists(f) && LocalMusic.Formats.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            });
            if (closed || job != importRevision) return;
            if (list.Count == 0) { Hint("没有找到支持的音乐文件"); return; }
            F.NoticeLife = 0; P.Files = list; await P.Open(0, true); Save(); await IndexFiles(list.ToArray());
        }
        catch (Exception ex) { Hint(ex.Message); }
    }

}

public static class Program
{
    internal static bool AtLogon(string[] args) => args is [StartupEntry.Argument];
    internal static string[] LaunchFiles(string[] args) => AtLogon(args) ? [] :
        args.Where(f => File.Exists(f) || Directory.Exists(f)).ToArray();
    internal static void NotifyExisting(string[] args, System.Threading.EventWaitHandle signal)
    {
        // A delayed logon launch must not reveal or activate a player the user
        // already opened and hid. A manual launch should still bring it back.
        if (!AtLogon(args)) signal.Set();
    }
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--self-check"])
        {
            Environment.ExitCode = PackageCheck.Verify();
            return;
        }
        // A second launch from Explorer restores the existing widget.
        using var signal = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset,
            @"Local\SonnyWave.Window.71E218D7", out bool first);
        if (!first) { NotifyExisting(args, signal); return; }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var widget = new Widget();
        var listener = System.Threading.ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            app.Dispatcher.InvokeAsync(() => { widget.Reveal(); widget.Hint("右键切换外观 · 拖入音乐开始播放"); });
        }, null, -1, false);
        app.MainWindow = widget;
        app.Startup += (_, _) => widget.StartWidget();
        try { app.Run(); } finally { listener.Unregister(null); }
    }
}
