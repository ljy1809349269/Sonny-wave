using System.Collections.Generic;
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Windows;
using SonnyWave;
using Microsoft.Web.WebView2.Core;
internal static class AccountChecks
{
    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
        Console.WriteLine("OK " + what);
    }
    sealed class Fixture : HttpMessageHandler
    {
        public bool Expired;
        public int Checks;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.Host != "music.163.com" || request.RequestUri.Scheme != "https") throw new InvalidOperationException();
            if (request.RequestUri.AbsolutePath.EndsWith("/player/url")) Checks++;
            var json = request.RequestUri.AbsolutePath switch
            {
                "/api/nuser/account/get" when !Expired => """{"code":200,"logged":true,"member":true,"profile":"sample","nickname":"tester"}""",
                "/api/nuser/account/get" => """{"code":200,"logged":false,"member":false}""",
                "/api/song/enhance/player/url" => """
                    {"code":200,"data":[
                    {"id":2,"code":200,"type":"mp3","url":"https://m1.music.126.net/sample","freeTrialInfo":{"end":30}},
                    {"id":1,"code":200,"type":"mp3","url":"https://m1.music.126.net/sample","freeTrialInfo":null},
                    {"id":3,"code":-110,"type":"mp3","url":null},
                    {"id":4,"code":200,"type":"mp3","url":"https://example.org/file"}]}
                    """,
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
    sealed class DeferredRights : IAccountRights
    {
        internal TaskCompletionSource<Dictionary<string, bool>> Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<Dictionary<string, bool>> Rights(MusicAccount session, IEnumerable<Song> songs,
            IProgress<(int, int)>? progress, CancellationToken ct) => Delay.Task;
    }
    static void RememberedPreference(Widget w)
    {
        // A preference is neither a login grant nor permission to keep
        // retrying an expired session. A pre-1.0.4 profile has no new flag.
        var old = SettingsStore.Parse("""{"RememberNetEase":true,"RememberQQ":true}"""u8.ToArray());
        Check(old.CanRestoreNetEase && !old.NetEaseSignInRequired, "existing remembered sessions are still checked");
        var attempt = new LoginProbe();
        for (int i=0; i<3; i++) attempt.Observe(false);
        Check(old.CanRestoreNetEase && attempt.Failures==3,"timeouts leave automatic restore available");
        old.EndNetEaseSession(expired:true);
        var saved = SettingsStore.Parse(SettingsStore.Export(old));
        var toolbar = new AccountToolbar(MusicServices.Net,false,saved.RememberNetEase);
        Check(saved.NetEaseSignInRequired && !saved.CanRestoreNetEase && saved.RememberQQ &&
            toolbar.Remember.IsChecked == true, "expiry preserves the checkbox across restart without silent sign-in");
        w.S.SetNetEasePreference(true,verified:false);
        Check(!w.P.Access.SignedIn && w.AccountDetail.Contains("扫码") && !w.S.CanRestoreNetEase,
            "remembering a choice does not grant access");
        w.S.SetNetEasePreference(false,verified:false);
        saved.SetNetEasePreference(true,verified:true);
        Check(saved.CanRestoreNetEase && !saved.NetEaseSignInRequired,"verified sign-in enables the next restore");
        saved.EndNetEaseSession(expired:false);
        Check(!saved.RememberNetEase && !saved.CanRestoreNetEase && !saved.NetEaseSignInRequired,
            "explicit sign-out clears the remembered choice");
        saved.SetNetEasePreference(false,verified:true);
        saved.EndNetEaseSession(expired:true);
        Check(!saved.RememberNetEase && !saved.CanRestoreNetEase && saved.RememberQQ,
            "expiry cannot opt a temporary login into persistence");
    }
    public static async Task Run(Widget w)
    {
        RememberedPreference(w);
        var probe = new LoginProbe();
        Check(probe.Observe(false) == LoginVerdict.Pending && probe.Observe(false) == LoginVerdict.Pending &&
            probe.Observe(true) == LoginVerdict.Pending && probe.Failures == 0,
            "two timeouts followed by one guest reply cannot discard a remembered login");
        Check(probe.Observe(true) == LoginVerdict.Pending && probe.Observe(true) == LoginVerdict.Expired,
            "three consecutive confirmed guest replies mark a saved session expired");
        probe = new LoginProbe();
        Check(probe.Observe(true) == LoginVerdict.Pending && probe.Observe(true) == LoginVerdict.Pending &&
            probe.Observe(false) == LoginVerdict.Pending && probe.Observe(true) == LoginVerdict.Pending &&
            probe.Observe(false) == LoginVerdict.Pending && probe.Observe(false) == LoginVerdict.Pending &&
            probe.Observe(false) == LoginVerdict.RetryLater, "an outage defers recovery without declaring expiry");
        probe = new LoginProbe();
        Check(Enumerable.Range(0, 7).All(i => probe.Observe(i % 2 == 0) == LoginVerdict.Pending) &&
            probe.Observe(false) == LoginVerdict.RetryLater &&
            LoginProbe.RetryDelay(1) == TimeSpan.FromSeconds(30) && LoginProbe.RetryDelay(2) == TimeSpan.FromMinutes(2) &&
            LoginProbe.RetryDelay(3) == null, "flapping connections and hidden browser retries are bounded");
        var ct = CancellationToken.None;
        var stub = new Fixture();
        using var login = new MusicAccount(stub);
        Check(await login.Verify(ct) && login.Label.Contains("会员"), "mock account verified");
        var s = w.F.Shelf;
        var songs = Enumerable.Range(1, 4).Select(i => new Song("track", "artist", "album", i.ToString(), Online: false, Cloud: true)).ToList();
        var list = new MixList(PlaylistLinks.Net, "30", "test", 4, songs);
        s.Library.Lists.Add(list); s.Select(0, list);
        var access = w.P.Access;
        access.Set(login);
        var update = await access.Refresh(MusicSources.Shared.NetEase, s.Library, true, null, ct);
        Check(!update.Expired && update.Extra == 1 && update.Sample == songs[0], "rights service verifies only the current session");
        s.Refilter();
        Check(s.Playable == 1 && w.P.CanPlay(songs[0]) && !w.P.CanPlay(songs[1]) && !w.P.CanPlay(songs[2]) && !w.P.CanPlay(songs[3]), "account-specific access, no previews, denied or unrelated origin");
        Check(songs.All(x => x.Online == false) && access.Extra(s.Library) == 1, "anonymous records unchanged");
        s.AvailableOnly = true; s.Refilter();
        Check(s.Count == 1, "member filter includes new title");
        s.AvailableOnly = false; s.AddedOnly = true; s.Refilter();
        Check(s.Count == 1 && w.P.Cue(s.Library, null) && w.P.CurrentCloud == songs[0], "new access filter and playback queue");
        Check(login.Nickname == "tester" && !w.AccountSummary.Contains("tester"), "private account name hidden by default");
        w.S.ShowAccountInfo = true;
        Check(w.AccountSummary.Contains("tester"), "identity display is opt-in");
        w.S.ShowAccountInfo = false;
        await access.Refresh(MusicSources.Shared.NetEase, s.Library, false, null, ct, incremental: true);
        Check(stub.Checks == 1 && access.Extra(s.Library) == 1, "incremental refresh reuses grants for the same account");
        await access.Refresh(MusicSources.Shared.NetEase, s.Library, false, null, ct);
        Check(stub.Checks == 2, "explicit refresh obtains fresh grants");
        var standalone = new MusicLibrary { Queue = [songs[0], songs[1], songs[0]] };
        await access.Refresh(MusicSources.Shared.NetEase, standalone, true, null, ct);
        Check(access.Rights.TryGetValue("1", out var ok) && ok && access.Rights.Count == 2, "check songs that survive only in a queue");
        await access.Refresh(MusicSources.Shared.NetEase, s.Library, true, null, ct);
        await RestoreAfterSignIn(songs, login);
        var delayed = new DeferredRights();
        var pending = access.Refresh(delayed, s.Library, true, null, ct);
        w.P.WaitFor("test", "waiting");
        access.Set(null); s.Refilter(); w.P.ReconcileQueue();
        delayed.Delay.SetResult(new() { ["1"] = true });
        try { await pending; throw new Exception("stale rights applied"); } catch (OperationCanceledException) { }
        Check(access.Rights.Count == 0 && !access.SignedIn && w.P.Linked && w.P.CurrentCloud == null, "logout invalidates late results and parked member queue");
        w.P.Independent();
        Check(!s.AddedOnly && w.P.CurrentCloud == null && s.Count == 4, "sign-out clears filter and queue");
        s.AvailableOnly = true; s.Refilter();
        Check(s.Count == 0 && !w.P.CanPlay(songs[0]), "sign-out restores public catalog");
        Check(w.P.Cue(s.Library, songs[0].Id) && w.P.WaitingForRights && w.P.CurrentCloud == null,
            "legacy saved member track waits for grants");
        access.Set(login, new Dictionary<string, bool> { ["1"] = true });
        w.P.ReconcileQueue();
        Check(w.P.CurrentCloud == songs[0] && !w.P.Playing, "legacy selection restored after login");
        access.Set(null);
        stub.Expired = true;
        Check(!await login.Verify(ct), "revoked account");
        Check(MusicAccount.Trusted("https://music.163.com/") && !MusicAccount.Trusted("https://music.163.com.example.org/") && !MusicAccount.Trusted("http://music.163.com/"), "login origin policy");
    }
    static async Task RestoreAfterSignIn(List<Song> songs, MusicAccount login)
    {
        string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(".check", "rights-" + Guid.NewGuid().ToString("N")));
        var store = new LibraryStore(root);
        var lib = store.Load();
        var available = songs[1] with { Id = "8", Online = true };
        lib.Queue = [songs[0], available, songs[0]];
        store.Save(lib);
        var prefs = new SettingsStore(root);
        prefs.Load();
        Check(prefs.Save(new Settings { Muted = true, QueueIndex = 2, QueueTime = 72.5 }), "pending grant fixture");
        var window = new Widget(true, root);
        try
        {
            await window.Initialize();
            var p = window.P;
            Check(p.CurrentCloud == available && !p.Playing, "only a public fallback is available before sign-in");
            window.Theme(); window.Save();
            var saved = new SettingsStore(root).Load();
            Check(saved.QueueIndex == 2 && saved.QueueTime == 72.5, "changing theme while awaiting sign-in preserves the selected occurrence");
            p.Access.Set(login, new Dictionary<string, bool> { ["1"] = true });
            p.ReconcileQueue();
            Check(p.CurrentCloud == songs[0] && p.CloudIndex == 2 && p.Seconds == 72.5 && !p.Playing,
                "sign-in restores the exact duplicate and time without autoplay");
            p.Access.Set(null);
            p.ReconcileQueue();
            Check(p.CurrentCloud == available && !p.Playing, "revocation parks the restricted item without losing the rest");
            window.AddToQueue(available, true);
            p.Access.Set(login, new Dictionary<string, bool> { ["1"] = true });
            p.ReconcileQueue();
            Check(p.CurrentCloud == available && p.CloudIndex == 1, "a queue edit supersedes deferred selection");
            p.Access.Set(null);
            Check(p.RestoreQueue([songs[0], songs[0]], 1, 12.5), "keep an entirely unavailable queue on disk");
            await p.Toggle();
            Check(!p.Playing && p.CurrentCloud == null, "restricted selection cannot fall back to demo playback");
            window.Save();
        }
        finally { window.P.Access.Set(null); window.Close(); }
        window = new Widget(true, root);
        try
        {
            await window.Initialize();
            var p = window.P;
            Check(!p.Playing && p.CurrentCloud == null && window.F.Shelf.Library.Queue.Count == 2,
                "all-restricted queue survives a closed guest session");
            p.Access.Set(login, new Dictionary<string, bool> { ["1"] = true });
            p.ReconcileQueue();
            Check(p.CurrentCloud == songs[0] && p.CloudIndex == 1 && p.Seconds == 12.5 && !p.Playing,
                "re-authorized queue resumes paused after restart");
        }
        finally { window.P.Access.Set(null); window.Close(); }
    }

    // Keep the HWND unshown throughout. This checks the real guest page and
    // official prompt. It never reads QR contents or a user's browser profile.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    public static async Task QuietWebsite(Widget w)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = deadline.Token;
        string fixture = System.IO.Path.GetFullPath(System.IO.Path.Combine(".check","guest-site-"+Guid.NewGuid().ToString("N")));
        using var guest = new MusicAccount(webFolder: fixture);
        // EnsureHandle() by itself doesn't attach a Window's visual tree.
        // Give WebView2 a connected WPF parent with WS_VISIBLE omitted.
        var settings = new System.Windows.Interop.HwndSourceParameters("Guest test",1000,750)
        {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        };
        using var source = new System.Windows.Interop.HwndSource(settings);
        var host = new System.Windows.Controls.Grid { Width=1000, Height=750 };
        host.Children.Add(guest.Browser);
        source.RootVisual = host;
        try
        {
            host.Measure(new Size(1000,750));
            host.Arrange(new Rect(0,0,1000,750));
            host.UpdateLayout();
            Check(!IsWindowVisible(source.Handle) && !w.IsVisible, "guest site host not shown");
            await guest.Navigate(false,ct);
            guest.Browser.Visibility = Visibility.Hidden;
            var web = guest.Browser.CoreWebView2;
            Check(guest.Ready && web.IsMuted && web.Profile.IsInPrivateModeEnabled &&
                !await guest.Verify(ct), "muted private guest page, no saved session");
            Check(!IsWindowVisible(source.Handle) && !w.IsVisible && !guest.Browser.IsVisible &&
                web.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Low, "hidden portal has a low memory target");
            Check(await web.ExecuteScriptAsync(MusicAccount.HeartReviewCommand("/song?id=1&unrelated=1"))=="false" &&
                await web.ExecuteScriptAsync(MusicAccount.HeartReviewCommand("https://example.invalid/"))=="false",
                "heart review rejects unrecognized URLs and parameters");
            host.Visibility = Visibility.Collapsed;
            host.UpdateLayout();
            // Guest-only route inspection. Never invoke a collection action
            // with this visitor, nor use a real account to test modifications.
            async Task<string> Page(string step) => await web.ExecuteScriptAsync(
                MusicAccount.HeartPageCommand(step,"186016","1")).WaitAsync(ct);
            bool routed=false, found=false;
            for (int pass=0; pass<50 && !found; pass++)
            {
                if (!routed) routed=await Page("goAdd")=="\"routed\"";
                if (routed) found=await Page("inspect")=="\"found\"";
                if (!found) await Task.Delay(200,ct);
            }
            if (!found)
            {
                Console.WriteLine(await web.ExecuteScriptAsync("""
                    (()=>{
                      const f=document.querySelector('#g_iframe'),d=f?.contentDocument;
                      return {outer:location.pathname,hash:location.hash.startsWith('#/song?id=186016'),
                        inner:d?.location.pathname, track:new URL(d?.location.href||location.href).searchParams.get('id')==='186016',
                        count:d?.querySelectorAll('a[data-res-action="fav"][data-res-type="18"][data-res-id="186016"]').length,
                        ready:d?.readyState,seen:!!d?.querySelector('a[data-res-action="fav"]')?.getClientRects().length};
                    })()
                    """));
            }
            Check(routed && found && !await guest.Verify(ct),"verified the exact official song collection button as a guest, without submitting");
            Check(await web.ExecuteScriptAsync(MusicAccount.HeartReviewCommand("/song?id=186016"))=="true" &&
                await Page("inspect")=="\"found\"", "review opens song details only, no account or playlist edits");
            host.Visibility = Visibility.Visible;
            host.UpdateLayout();
            bool ready = false;
            for (int pass=0; pass<12 && !ready; pass++)
            {
                ready = await guest.OpenLogin().WaitAsync(ct);
                if (!ready) await Task.Delay(400,ct);
            }
            Check(ready, "official NetEase login control detected");
            bool visible = false;
            for (int pass=0; pass<24 && !visible; pass++)
            {
                visible = (await guest.Prompt().WaitAsync(ct)).Contains("App 扫码");
                if (!visible) await Task.Delay(450,ct);
            }
            Check(visible && !IsWindowVisible(source.Handle) && !guest.Verified && !guest.Browser.IsVisible && web.IsMuted,
                "official QR prompt detected inside a hidden guest page, no code collected");
        }
        finally { source.RootVisual = null; }
    }

    public static async Task Website(Widget w)
    {
        var ct = CancellationToken.None;
        using var guest = new MusicAccount(webFolder: System.IO.Path.GetFullPath(".check/guest-web"));
        var host = new Window { Width = 1000, Height = 750, Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false, Opacity = 0, WindowStyle = WindowStyle.None, Content = guest.Browser };
        host.Show();
        try
        {
            await guest.Navigate(false, ct);
            Check(guest.Ready && !await guest.Verify(ct), "website responds to guest");
            Check(await guest.OpenLogin(), "official login opens");
            for (int i = 0; i < 15 && !(await guest.Prompt()).Contains("App 扫码"); i++) await Task.Delay(450);
            Check((await guest.Prompt()).Contains("App 扫码"), "website renders QR");
            void Measure(string name)
            {
                long working = 0, owned = 0;
                int opened = 0;
                foreach (var info in guest.Browser.CoreWebView2.Environment.GetProcessInfos())
                {
                    try
                    {
                        using var process = System.Diagnostics.Process.GetProcessById(info.ProcessId);
                        working += process.WorkingSet64;
                        owned += process.PrivateMemorySize64;
                        opened++;
                    }
                    catch (ArgumentException) { }
                }
                Check(opened > 0 && working > 0 && owned > 0, "WebView2 isolated process counters");
                Console.WriteLine($"Login {name} WebView2 processes={opened}, working sum={working / 1048576d:F2} MiB (includes shared pages), private sum={owned / 1048576d:F2} MiB");
            }
            Measure("guest");
            host.Hide();
            await Task.Delay(5000);
            Check(guest.Browser.CoreWebView2.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Low,
                "hidden WebView requests low memory target");
            Measure("hidden");
            Check(!await guest.Verify(ct), "hidden session status");
            host.Show();
            Check(guest.Browser.CoreWebView2.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Normal,
                "showing login restores normal WebView budget");
        }
        finally { host.Close(); }
    }
}
