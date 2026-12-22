using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using NAudio.Wave;
using SonnyWave;

internal static class WebAudioChecks
{
    const string Origin = "https://player.test";
    // No online account or website. A local, silent PCM sample exercises the
    // same media controls and status script with the actual WebView2 engine.
    const string Page = """
    <!doctype html><html lang="en"><meta charset="utf-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'self'; media-src data:; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
    <style>
    .player_progress__inner {height:16px; width:320px; background:#ccc}
    .player_progress__play {height:16px; width:0; background:#666}
    </style>
    <button id="select"><i class="mod_btn_green__icon_play">Local audio test</i></button>
    <section hidden><a class="btn_big_play" href="#">Play</a>
    <div class="player_music__info"><a id="track">Test</a></div>
    <span class="player_music__time">00:00 / 00:10</span>
    <div class="player_progress"><div class="player_progress__inner" id="seek"></div></div>
    <div class="player_progress player_voice"><div class="player_progress__inner" id="volume">
    <div class="player_progress__play"></div></div></div>
    <audio src="silent.wav" muted></audio></section>
    <script>
    const q=s=>document.querySelector(s), media=q("audio"), button=q(".btn_big_play");
    media.muted=true;
    q("#track").href="/songDetail/"+location.search.slice(1);
    const tick=()=>{
      q(".player_music__time").textContent="00:"+String(Math.floor(media.currentTime)).padStart(2,"0")+" / 00:10";
      button.className=media.paused?"btn_big_play":"btn_big_play btn_big_play--pause";
    };
    for(const name of ["timeupdate","play","pause","ended","seeked"])media.addEventListener(name,tick);
    q("#select").onclick=e=>{
      q("#select").hidden=true;q("section").hidden=false;media.play();
    };
    button.onclick=e=>{e.preventDefault();if(media.paused)media.play();else media.pause()};
    function fraction(e){const b=e.currentTarget.getBoundingClientRect();return Math.min(1,Math.max(0,(e.clientX-b.left)/b.width))}
    q("#seek").onclick=e=>{media.currentTime=media.duration*fraction(e)};
    q("#volume").onclick=e=>{media.volume=fraction(e);q(".player_progress__play").style.width=(media.volume*100)+"%"};
    </script></html>
    """;
    internal sealed class Site : IQQSite
    {
        readonly HwndSource host = new(new HwndSourceParameters("Sonny PCM fixture")
            { WindowStyle = unchecked((int)0x80000000), Width = 900, Height = 630, PositionX = -28000, PositionY = -28000 });
        CoreWebView2Controller? controller;
        internal CoreWebView2 Browser => controller!.CoreWebView2;
        public bool Muted { set { if (controller != null) Browser.IsMuted = true; } }
        internal async Task Initialize()
        {
            string folder = Path.GetFullPath(Path.Combine(".check", "qq-playback-media"));
            string content = Path.Combine(folder,"fixture");
            Directory.CreateDirectory(content);
            using var audio = new MemoryStream();
            using (var wave = new WaveFileWriter(audio, new WaveFormat(16000,16,1)))
                wave.Write(new byte[320000],0,320000);
            File.WriteAllText(Path.Combine(content,"index.html"), Page.Replace("silent.wav", "data:audio/wav;base64,"+Convert.ToBase64String(audio.ToArray())));
            var env = await CoreWebView2Environment.CreateAsync(null,Path.Combine(folder,"Web"));
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "PCM"; options.IsInPrivateModeEnabled = true;
            controller = await env.CreateCoreWebView2ControllerAsync(host.Handle,options);
            controller.Bounds = new System.Drawing.Rectangle(0,0,900,630);
            Browser.IsMuted = true;
            controller.IsVisible = true;
            Browser.NavigationStarting += (_,e)=>{ if (!e.Uri.StartsWith(Origin+"/",StringComparison.Ordinal)) e.Cancel = true; };
            Browser.SetVirtualHostNameToFolderMapping("player.test",content,CoreWebView2HostResourceAccessKind.DenyCors);
        }
        internal async Task<JsonDocument> Project(string path, string json, CancellationToken ct)
        {
            // Only local test content is loaded. Treat the anonymous site's reply as JSON data.
            if (!Browser.Source.StartsWith(Origin + "/", StringComparison.Ordinal)) throw new InvalidOperationException();
            var js = MusicAccount.RecommendationProjection + "(" + JsonSerializer.Serialize(path) + ", JSON.parse(" +
                JsonSerializer.Serialize(json) + "))";
            var result = await Browser.ExecuteScriptAsync(js).WaitAsync(TimeSpan.FromSeconds(6), ct);
            return JsonDocument.Parse(result);
        }
        public async Task Navigate(string address, CancellationToken ct)
        {
            var mid = new Uri(address).Segments[^1];
            if (!MusicServices.QQMid(mid)) throw new InvalidDataException();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(object? _, CoreWebView2NavigationCompletedEventArgs args)
            { if (args.IsSuccess) ready.TrySetResult(); else ready.TrySetException(new IOException("local content")); }
            Browser.NavigationCompleted += Done;
            try
            {
                Browser.Navigate(Origin + "/index.html?" + mid);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10),ct);
            }
            finally { Browser.NavigationCompleted -= Done; }
        }
        public async Task<QQPageState> Read(string action="",double value=0)
        {
            var script = QQControls.Script(action,value).Replace("https://y.qq.com",Origin,StringComparison.Ordinal);
            var result = await Browser.ExecuteScriptAsync(script);
            return JsonSerializer.Deserialize<QQPageState>(result) ?? new();
        }
        public Task<bool> Login(CancellationToken ct) => throw new InvalidOperationException("a local test must not sign in");
        public Task Logout()=>Task.CompletedTask;
        public void Reset() { if(controller!=null) Browser.IsMuted=true; }
        public void Dispose() { controller?.Close();controller=null;host.Dispose(); }
    }
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }

    internal static async Task Profiles(Widget w)
    {
        var scope = Path.GetFullPath(Path.Combine(".check","profiles-"+Guid.NewGuid().ToString("N")));
        var folder = Path.Combine(scope,"home");
        Directory.CreateDirectory(folder);
        var storage = new AppStorage(folder);
        string path = Path.Combine(folder, "fixture");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "state.html"), "<html lang='en'>Test marker</html>");
        var host = new System.Windows.Window { ShowActivated = false, ShowInTaskbar = false, Left = -29000, Top = -29000 };
        var handle = new WindowInteropHelper(host).EnsureHandle();
        var env = await CoreWebView2Environment.CreateAsync(null, storage.Web);
        async Task<CoreWebView2Controller> Open(string name)
        {
            var options = env.CreateCoreWebView2ControllerOptions(); options.ProfileName = name;
            var controller = await env.CreateCoreWebView2ControllerAsync(handle, options);
            controller.IsVisible = false;
            var browser = controller.CoreWebView2;
            browser.IsMuted = true;
            browser.SetVirtualHostNameToFolderMapping("player.test",path,CoreWebView2HostResourceAccessKind.DenyCors);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            browser.NavigationCompleted += (_,e) => { if(e.IsSuccess) ready.TrySetResult(); };
            browser.Navigate(Origin+"/state.html");
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return controller;
        }
        CoreWebView2Controller? net=null, qq=null;
        try
        {
            net=await Open("SonnyMusic"); qq=await Open(AppStorage.QQProfile);
            var a = net.CoreWebView2; var b = qq.CoreWebView2;
            Check(Directory.Exists(storage.ProfilePath) && Directory.Exists(storage.QQProfilePath) && storage.ProfilePath != storage.QQProfilePath,
                "both web profiles have distinct cache paths");
            await a.ExecuteScriptAsync("localStorage.setItem('fixture','a')");
            await b.ExecuteScriptAsync("localStorage.setItem('fixture','b')");
            async Task<string> Read(CoreWebView2 view) => await view.ExecuteScriptAsync("localStorage.getItem('fixture')");
            Check(await Read(a)=="\"a\"" && await Read(b)=="\"b\"","isolated local test markers");
            await storage.ClearWebCache(host);
            Check(await Read(a)=="\"a\"" && await Read(b)=="\"b\"", "web cache clear preserves both site sessions");
            storage.ChooseDirectory(Path.Combine(scope,"custom cache"));
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            env.BrowserProcessExited += (_,_) => exited.TrySetResult();
            qq.Close(); net.Close(); qq=null; net=null;
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var moved = await Task.Run(() => new AppStorage(folder));
            Check(moved.Location.Custom && moved.Location.Owned() && !Directory.Exists(storage.ProfilePath),
                "relocate the real WebView2 user folder only after browser shutdown");
            storage = moved;
            env = await CoreWebView2Environment.CreateAsync(null,storage.Web);
            net = await Open("SonnyMusic"); qq = await Open(AppStorage.QQProfile);
            a = net.CoreWebView2; b = qq.CoreWebView2;
            Check(await Read(a)=="\"a\"" && await Read(b)=="\"b\"" &&
                LocalFolders.Within(a.Profile.ProfilePath, storage.Web) && LocalFolders.Within(b.Profile.ProfilePath, storage.Web),
                "real WebView2 session markers and profile separation survive relocation");
            await storage.ClearWebCache(host);
            Check(await Read(a)=="\"a\"" && await Read(b)=="\"b\"","clear in custom folder leaves both site stores intact");
            await b.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            Check(await Read(a)=="\"a\"" && await Read(b)=="null", "QQ profile sign-out leaves the separate NetEase profile intact");
            await a.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            Check(!host.IsVisible && !w.IsVisible && w.DesktopHandle==IntPtr.Zero,"no user interface during profile checks");
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            env.BrowserProcessExited += (_,_) => stopped.TrySetResult();
            qq.Close(); net.Close(); qq=null; net=null;
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Check(await Task.Run(() => SonnyWave.Setup.RemoveProfile.Erase(folder)) &&
                !Directory.Exists(storage.ProfilePath) && !Directory.Exists(storage.QQProfilePath) &&
                File.Exists(Path.Combine(path,"state.html")),"confirmed erase removes closed WebView2 profiles without removing user files");
        }
        finally { qq?.Close(); net?.Close(); host.Close(); }
    }

    public static async Task Run(Widget w)
    {
        await Profiles(w);
        var page = new Site();
        using var player = new QQWebPlayback(page);
        await page.Initialize();
        player.Level(.38f,true);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.Failed=message=>completed.TrySetException(new Exception(message.Message));
        player.Ended=()=>completed.TrySetResult();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var result = await player.Start("001AAAA0000001",0,false,timeout.Token);
        Check(result==QQStart.Playing && player.Playing && player.Duration==10, "WebView2 decoded silent local PCM, same playback bridge");
        var running = await page.Read();
        for (int i=0; i < 30 && running.Seconds < 1; i++) { await Task.Delay(100); running=await page.Read(); }
        Check(running.Playing && running.Seconds>0 && Math.Abs(running.Volume-.38)<.02, "web audio advances and level controls work");
        await player.Toggle(); await Task.Delay(450);
        var paused = await page.Read();
        Check(!player.Playing && !paused.Playing,"web pause reflected by actual media element");
        await player.Seek(.61); await Task.Delay(400);
        var seek = await page.Read();
        Check(seek.Seconds==6 && !seek.Playing, "actual media position after paused seek");
        await player.Toggle();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(9));
        Check(!player.Playing && !player.Loaded && !w.IsVisible && w.DesktopHandle==IntPtr.Zero, "finished playback, no native player or desktop input");
    }
}
