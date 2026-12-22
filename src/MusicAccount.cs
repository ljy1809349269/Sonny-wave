using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
namespace SonnyWave;

// NetEase owns its login UI and cookies inside an app-specific WebView2 profile.
// Return only the fields used for account status, playback, personalized lists and hearts.
internal sealed partial class MusicAccount : IDisposable
{
    const string Site = "https://music.163.com/";
    readonly string folder;
    readonly HttpClient api;
    readonly Dictionary<string, TaskCompletionSource<string>> pending = new();
    internal WebView2 Browser { get; } = new();
    internal bool Verified { get; private set; }
    internal string Label { get; private set; } = "网易云音乐";
    internal string Nickname { get; private set; } = "";
    internal string? Avatar { get; private set; }
    internal string ProfileKey { get; private set; } = "";
    internal bool Ready { get; private set; }
    internal bool Disposed { get; private set; }
    internal MusicAccount(HttpMessageHandler? mock = null, string? webFolder = null)
    {
        customHearts = mock as IHeartTransport;
        folder = webFolder ?? Path.Combine(AppStorage.Home, "Web");
        api = new HttpClient(mock ?? new SiteRequests(this)) { Timeout = TimeSpan.FromSeconds(18) };
    }
    internal static bool Trusted(string source) => Uri.TryCreate(source, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IdnHost == "music.163.com" && u.IsDefaultPort && u.UserInfo == "";
    internal async Task Navigate(bool remember, CancellationToken ct)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, folder).WaitAsync(ct);
        var opts = env.CreateCoreWebView2ControllerOptions();
        opts.ProfileName = remember ? "SonnyMusic" : "SonnyGuest";
        opts.IsInPrivateModeEnabled = !remember;
        await Browser.EnsureCoreWebView2Async(env, opts).WaitAsync(ct);
        var web = Browser.CoreWebView2;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.Settings.AreBrowserAcceleratorKeysEnabled = false;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.DownloadStarting += (_, e) => e.Cancel = true;
        web.NavigationStarting += (_, e) =>
        {
            if (!Trusted(e.Uri)) { e.Cancel = true; return; }
            // A full page refresh destroys the script that was going to send the reply.
            foreach (var call in pending.Values) call.TrySetException(new HttpRequestException("Navigation"));
        };
        web.WebMessageReceived += Receive;
        web.IsMuted = true;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        web.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess && Trusted(web.Source)) done.TrySetResult(true);
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) done.TrySetException(new HttpRequestException(e.WebErrorStatus.ToString()));
        };
        web.Navigate(Site);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(35), ct);
        Ready = true;
        Browser.IsVisibleChanged += VisibilityChanged;
        UpdateMemoryTarget();
    }

    // A hidden website must still be able to answer a grant request. Ask the
    // WebView runtime to reclaim idle pages without suspending its scripts.
    void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateMemoryTarget();
    void UpdateMemoryTarget()
    {
        if (!Ready || Disposed) return;
        try
        {
            Browser.CoreWebView2.MemoryUsageTargetLevel = Browser.IsVisible ?
                CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
        }
        catch (Exception) { /* This is optional on older WebView2 runtimes. */ }
    }
    internal async Task<bool> OpenLogin()
    {
        if (!Ready || !Trusted(Browser.CoreWebView2.Source)) return false;
        string result = await Browser.ExecuteScriptAsync("""
        (()=>{
          if(location.origin!=='https://music.163.com')return false;
          if(document.querySelector('#login-qrcode')?.getBoundingClientRect().height>0)return true;
          const link=document.querySelector('a.link[data-action="login"]');
          if(!link)return false;
          link.click();return true;
        })()
        """);
        return result == "true";
    }
    internal async Task<string> Prompt()
    {
        if (!Ready || !Trusted(Browser.CoreWebView2.Source)) return "正在连接网易云…";
        var state = await Browser.ExecuteScriptAsync("""
            (()=>{
              if(location.origin!=='https://music.163.com')return 0;
              const text=document.body?.innerText||'';
              if(/扫码成功|请在手机上确认|等待确认/.test(text))return 2;
              if(/二维码已失效|二维码已过期/.test(text))return 3;
              if(/扫码登录/.test(text)&&[...document.querySelectorAll('canvas,#login-qrcode')].some(x=>x.getBoundingClientRect().height>60))return 1;
              return 0;
            })()
            """);
        return state switch
        {
            "1" => "请用网易云音乐 App 扫码，手机确认后请等窗口显示账号状态",
            "2" => "已扫码，等待网易云官网确认登录，请保持窗口打开",
            "3" => "二维码已过期，请点击网页中的刷新按钮",
            _ => "正在核对账号。如果下方仍未登录，请点官网「登录」并完成验证"
        };
    }
    void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Trusted(e.Source)) return;
        try
        {
            using var value = JsonDocument.Parse(e.WebMessageAsJson);
            var root = value.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ticket", out var key) || key.ValueKind != JsonValueKind.String ||
                !pending.TryGetValue(key.GetString()!, out var job)) return;
            if (root.TryGetProperty("result", out var body) && body.ValueKind == JsonValueKind.Object) job.TrySetResult(body.GetRawText());
            else job.TrySetException(new HttpRequestException("NetEase session request failed"));
        }
        catch (JsonException) { }
    }
    // Keep the projection independently testable with an anonymous response.
    // In particular, do not forward recommendation reasons, profile data or tokens.
    internal const string RecommendationProjection = """
        ((path,v)=>{
          const text=(x,n=350)=>typeof x==='string'?x.slice(0,n):'';
          if(path==='/api/v3/discovery/recommend/songs'){
            const rows=Array.isArray(v.data?.dailySongs)?v.data.dailySongs:[];
            return {code:v.code,data:{dailySongs:rows.slice(0,200).map(x=>({
              id:String(x?.id||''),name:text(x?.name),
              ar:(Array.isArray(x?.ar)?x.ar:[]).slice(0,32).map(a=>({name:text(a?.name)})),
              al:{name:text(x?.al?.name),picUrl:text(x?.al?.picUrl)}
            }))}};
          }
          if(path==='/api/discovery/recommend/resource'){
            const rows=Array.isArray(v.recommend)?v.recommend:[];
            return {code:v.code,recommend:rows.slice(0,100).map(x=>({
              id:String(x?.id||''),name:text(x?.name),trackCount:Number(x?.trackCount||0),
              picUrl:text(x?.picUrl||x?.coverImgUrl)
            }))};
          }
          return null;
        })
        """;

    sealed class SiteRequests(MusicAccount owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!;
            if (request.Method != HttpMethod.Get || !Trusted(url.AbsoluteUri) ||
                url.AbsolutePath is not ("/api/nuser/account/get" or "/api/song/enhance/player/url") &&
                !(owner.Verified && NetEaseProvider.RecommendationPath(url.AbsolutePath)))
                throw new InvalidOperationException();
            string result = await owner.Browser.Dispatcher.InvokeAsync(() => owner.Fetch(url, ct)).Task.Unwrap();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result) };
        }
    }
    async Task<string> Fetch(Uri uri, CancellationToken ct, HeartRequest? heart = null)
    {
        ct.ThrowIfCancellationRequested();
        if (Disposed || !Ready || !Trusted(Browser.CoreWebView2.Source)) throw new InvalidOperationException();
        string ticket = Guid.NewGuid().ToString("N");
        var task = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Add(ticket, task);
        try
        {
            if (heart != null && !Matches(heart)) throw new UnauthorizedAccessException();
            string script = heart != null ? HeartScript(heart, ticket) : $$"""
            (()=>{
             if(location.origin!=='https://music.163.com')return false;
             const ticket={{JsonSerializer.Serialize(ticket)}};
             const url=new URL({{JsonSerializer.Serialize(uri.AbsoluteUri)}});
             const reply=result=>window.chrome.webview.postMessage({ticket,result});
             fetch(url,{credentials:'same-origin',cache:'no-store',redirect:'error'}).then(r=>r.json()).then(v=>{
               if(url.pathname==='/api/nuser/account/get'){
                 reply({code:v.code,logged:Boolean(v.account?.id||v.profile?.userId),member:Number(v.profile?.vipType||0)>0,
                   profile:String(v.account?.id||v.profile?.userId||''),nickname:String(v.profile?.nickname||'').slice(0,48),
                   avatar:String(v.profile?.avatarUrl||'').slice(0,512)});
               }else if(url.pathname==='/api/v3/discovery/recommend/songs'||url.pathname==='/api/discovery/recommend/resource'){
                 reply({{RecommendationProjection}}(url.pathname,v));
               }else{
                 reply({code:v.code,data:(v.data||[]).map(x=>({id:x.id,code:x.code,type:x.type,url:x.url,freeTrialInfo:x.freeTrialInfo?true:null}))});
               }
             }).catch(()=>reply(null));return true;
            })()
            """;
            if (await Browser.ExecuteScriptAsync(script) != "true") throw new HttpRequestException();
            return await task.Task.WaitAsync(TimeSpan.FromSeconds(Verified ? 12 : 5), ct);
        }
        finally { pending.Remove(ticket); }
    }
    internal Task<T> Send<T>(Func<HttpClient, Task<T>> run) => run(api);
    internal async Task<bool> Verify(CancellationToken ct)
    {
        using var res = await api.GetAsync(Site + "api/nuser/account/get?timestamp=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
        var root = doc.RootElement;
        if (root.GetProperty("code").GetInt32() != 200) throw new HttpRequestException();
        ct.ThrowIfCancellationRequested();
        Verified = root.GetProperty("logged").GetBoolean();
        Label = !Verified ? "网易云登录" : root.GetProperty("member").GetBoolean() ? "网易云会员" : "网易云已登录";
        Nickname = Verified ? new string(root.Str("nickname").Where(c => !char.IsControl(c)).Take(48).ToArray()) : "";
        ProfileKey = Verified ? root.Str("profile") : "";
        Avatar = Verified && root.Str("avatar") is { Length: > 0 and <= 512 } link ? link : null;
        return Verified;
    }
    internal async Task Logout()
    {
        Verified = false;
        try
        {
            if (Ready) await Browser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
        }
        finally { Dispose(); }
    }
    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true; Verified = false; Ready = false;
        Nickname = ProfileKey = ""; Avatar = null;
        foreach (var job in pending.Values) job.TrySetCanceled();
        pending.Clear();
        Browser.IsVisibleChanged -= VisibilityChanged;
        api.Dispose(); Browser.Dispose();
    }
}
