using Rectangle = System.Drawing.Rectangle;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;

namespace SonnyWave;

internal interface IQQSite : IDisposable
{
    bool Muted { set; }
    Task Navigate(string address, CancellationToken ct);
    Task<QQPageState> Read(string action = "", double value = 0);
    Task<bool> Login(CancellationToken ct);
    void Reset();
    Task Logout();
}

// A lazily created, app-only WebView profile. Only the site's sign-in page
// can become visible. Test instances never show their native parent.
internal sealed class QQSite : IQQSite
{
    readonly Window? owner;
    readonly string folder;
    readonly Func<bool> remember;
    readonly Action<bool> persist;
    readonly SemaphoreSlim setup = new(1, 1);
    Window? dialog;
    CoreWebView2Controller? controller;
    CoreWebView2? Web => controller?.CoreWebView2;
    AccountToolbar? tools;
    CheckBox? rememberBox;
    TextBlock? message;
    bool disposed, privateMode, loggingIn, cancelled, reload;
    int epoch;
    TaskCompletionSource<bool>? navigating;
    string? target;
    ulong? navigationId;

    internal QQSite(Window? owner, string webFolder, Func<bool> remember, Action<bool> persist)
    {
        this.owner = owner;
        folder = webFolder;
        this.remember = remember;
        this.persist = persist;
    }

    internal bool Created => controller != null;
    internal bool Visible => dialog?.IsVisible == true;
    internal CoreWebView2Environment? Environment => Web?.Environment;
    internal void ActivateLogin() { if (owner != null && dialog?.IsVisible == true) dialog.Activate(); }
    public bool Muted
    {
        set { try { if (Web is { } web) web.IsMuted = value; } catch { } }
    }

    Window BuildWindow()
    {
        var host = new Window
        {
            Title = "Sonny wave · QQ 音乐官方登录",
            ShowActivated = owner != null,
            WindowStartupLocation = owner == null ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };
        var area=owner is Widget widget ? widget.ToolsArea : SystemParameters.WorkArea;
        AccountToolbar.Position(host,area,new(926,720),new(430,360));
        if (owner == null) { host.Left = -29000; host.Top = -29000; }
        else host.Owner = owner;
        tools = new AccountToolbar(MusicServices.QQ,owner is Widget { F.Dark:true },remember());
        rememberBox = tools.Remember;
        message = tools.Status;
        host.Background=tools.Background;
        host.Content = new Grid { Children={tools} };
        tools.SizeChanged += (_,_) => Layout();
        host.SizeChanged += (_, _) => Layout();
        host.DpiChanged += (_, _) => Layout();
        host.Closing += (_, e) =>
        {
            if (disposed) return;
            e.Cancel = true;
            cancelled = true;
            host.Hide();
        };
        host.KeyDown += (_,args) =>
        {
            if (args.Key==System.Windows.Input.Key.Escape) { args.Handled=true; host.Close(); }
        };
        tools.ReloadRequested += () => { reload = true; message.Text = "正在重新加载官网…"; };
        tools.RememberChanged += () =>
        {
            if (loggingIn) reload = true;
        };
        return host;
    }

    void Layout()
    {
        if (controller == null || dialog == null) return;
        if (!loggingIn || !dialog.IsVisible)
        {
            controller.Bounds = new Rectangle(0, 0, 1200, 820);
            controller.ZoomFactor = 1;
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(dialog);
        var size = ((FrameworkElement)dialog.Content).RenderSize;
        int w = Max(1, (int)(size.Width * dpi.DpiScaleX));
        double header = tools?.ActualHeight ?? 0;
        int top = (int)Ceiling(header*dpi.DpiScaleY);
        int h = Max(1, (int)(size.Height*dpi.DpiScaleY)-top);
        controller.Bounds = new Rectangle(0,top,w,h);
        controller.ZoomFactor = Clamp(Min(size.Width/860,(size.Height-header)/570),.45,1);
    }

    async Task Ensure(bool saveSession, CancellationToken ct)
    {
        await setup.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (controller != null && saveSession == !privateMode) return;
            CloseController();
            var host = dialog ??= BuildWindow();
            var hwnd = new WindowInteropHelper(host).EnsureHandle();
            var env = await CoreWebView2Environment.CreateAsync(null, folder).WaitAsync(TimeSpan.FromSeconds(20), ct);
            ct.ThrowIfCancellationRequested();
            var opts = env.CreateCoreWebView2ControllerOptions();
            opts.ProfileName = saveSession ? AppStorage.QQProfile : "SonnyQQGuest";
            opts.IsInPrivateModeEnabled = !saveSession;
            var created = await env.CreateCoreWebView2ControllerAsync(hwnd, opts);
            if (disposed || ct.IsCancellationRequested) { created.Close(); throw new OperationCanceledException(ct); }
            controller = created;
            privateMode = !saveSession;
            var web = created.CoreWebView2;
            web.IsMuted = true;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsPasswordAutosaveEnabled = false;
            web.Settings.IsGeneralAutofillEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreBrowserAcceleratorKeysEnabled = false;
            web.Settings.IsWebMessageEnabled = false;
            web.Settings.AreDefaultScriptDialogsEnabled = false;
            web.Settings.IsStatusBarEnabled = false;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.NavigationStarting += (_, e) =>
            {
                if (e.Uri != "about:blank" && !QQControls.Trusted(e.Uri)) { e.Cancel = true; return; }
                if (controller == created && navigating != null && target == e.Uri) navigationId = e.NavigationId;
            };
            web.NavigationCompleted += (_, e) =>
            {
                if (controller != created || e.NavigationId != navigationId || navigating == null) return;
                if (e.IsSuccess && QQControls.Trusted(web.Source)) navigating?.TrySetResult(true);
                else if (!e.IsSuccess) navigating?.TrySetException(new HttpRequestException("QQ music navigation failed " + e.WebErrorStatus));
            };
            web.ProcessFailed += (_, e) =>
            {
                if (controller != created || e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
                navigating?.TrySetException(new HttpRequestException("QQ music player disconnected"));
                CloseController();
            };
            Layout();
        }
        finally { setup.Release(); }
    }

    public async Task Navigate(string address, CancellationToken ct)
    {
        if (!QQControls.Trusted(address)) throw new InvalidDataException();
        if (controller == null) await Ensure(remember(), ct);
        ct.ThrowIfCancellationRequested();
        await NavigateCore(address, ct);
    }

    async Task NavigateCore(string address, CancellationToken ct)
    {
        var web = Web ?? throw new HttpRequestException();
        Muted = true;
        // The WPF parent remains hidden outside sign-in. A hidden controller
        // defers media loading even when its page already shows a play button.
        controller!.IsVisible = true;
        try { web.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }
        navigating?.TrySetCanceled();
        target = address; navigationId = null;
        var job = navigating = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            web.Navigate(address);
            await job.Task.WaitAsync(TimeSpan.FromSeconds(24), ct);
        }
        finally { if (navigating == job) navigating = null; }
    }

    public async Task<QQPageState> Read(string action = "", double value = 0)
    {
        var web = Web ?? throw new HttpRequestException();
        if (!QQControls.Trusted(web.Source)) return new();
        string raw = await web.ExecuteScriptAsync(QQControls.Script(action, value)).WaitAsync(TimeSpan.FromSeconds(5));
        if (web != Web || raw.Length > 4096 || raw == "null") return new();
        return JsonSerializer.Deserialize<QQPageState>(raw) ?? new();
    }

    public async Task<bool> Login(CancellationToken ct)
    {
        if (owner == null) return false;
        var host = dialog ??= BuildWindow();
        if (loggingIn) { host.Activate(); return false; }
        int version = ++epoch;
        loggingIn = true;
        cancelled = false;
        reload = true;
        bool opened = false;
        int stable = 0;
        try
        {
            rememberBox!.IsChecked = remember();
            message!.Text = "正在打开 QQ 音乐官网…";
            host.Show();
            host.Activate();
            Layout();
            while (!cancelled && version == epoch && !disposed)
            {
                ct.ThrowIfCancellationRequested();
                if (reload)
                {
                    reload = false; opened = false; stable = 0;
                    message.Text = "正在打开 QQ 音乐官网…";
                    bool keep = rememberBox.IsChecked == true;
                    await Ensure(keep, ct);
                    if (version != epoch || cancelled) return false;
                    await NavigateCore(QQControls.Home, ct);
                    if (version != epoch || cancelled) return false;
                    message.Text = "用 QQ 或微信登录 QQ 音乐，完成后会自动返回。";
                }
                var state = await Read();
                if (version != epoch || cancelled) return false;
                // A preference change while a page read was in flight must
                // reopen the requested profile before accepting any identity.
                if (reload || rememberBox.IsChecked == privateMode) { reload = true; continue; }
                if (state.Signed && !state.Login)
                {
                    if (++stable >= 2)
                    {
                        persist(!privateMode);
                        return true;
                    }
                }
                else
                {
                    stable = 0;
                    if (!opened && state.Guest && !state.Login)
                    {
                        await Task.Delay(350, ct);
                        if (version != epoch || cancelled) return false;
                        opened = (await Read("login")).Done;
                    }
                }
                await Task.Delay(600, ct);
            }
            return false;
        }
        finally
        {
            if (version == epoch && !disposed)
            {
                loggingIn = false;
                host.Hide();
                Layout();
            }
        }
    }

    public void Reset()
    {
        ++epoch;
        cancelled = true;
        loggingIn = false;
        Muted = true;
        navigating?.TrySetCanceled();
        navigating = null;
        try
        {
            if (dialog?.IsVisible == true) dialog.Hide();
            if (Web is { } web)
            {
                web.Stop();
                web.Navigate("about:blank");
                controller!.IsVisible = false;
                web.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }
        }
        catch { CloseController(); }
    }

    public async Task Logout()
    {
        Reset();
        bool savedProfile = remember();
        if (controller != null)
        {
            var profile = controller.CoreWebView2.Profile;
            bool persistent = !privateMode;
            await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            CloseController();
            if (persistent) savedProfile = false;
        }
        if (savedProfile)
        {
            await Ensure(true, CancellationToken.None);
            await Web!.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            CloseController();
        }
        persist(false);
    }

    void CloseController()
    {
        var prior = controller;
        controller = null;
        try { prior?.Close(); } catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Reset();
        CloseController();
        dialog?.Close(); dialog = null;
    }
}
