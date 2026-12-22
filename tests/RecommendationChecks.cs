using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NAudio.Wave;
using SonnyWave;

internal static class RecommendationChecks
{
    static void Check(bool pass, string label)
    {
        if (!pass) throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }
    internal sealed class Session : HttpMessageHandler, IHeartTransport
    {
        internal int DayRequests, PickRequests, GrantRequests;
        internal bool Offline, Expired, Empty, NoPicks;
        internal string User = "70001";
        internal readonly HeartChecks.Remote Remote = new();
        public Task<byte[]> RunHeart(MusicAccount.HeartRequest call, CancellationToken ct) =>
            Remote.Respond(call, User, Expired, ct);
        internal TaskCompletionSource? Delay;
        internal TaskCompletionSource Began = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri is not { } url || !MusicAccount.Trusted(url.AbsoluteUri)) throw new InvalidOperationException();
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException();
            string result;
            switch (url.AbsolutePath)
            {
                case "/api/nuser/account/get":
                    result = JsonSerializer.Serialize(new { code = 200, logged = !Expired, member = false, profile = Expired ? "" : User });
                    break;
                case NetEaseProvider.DailyPath:
                    DayRequests++;
                    if (Offline) throw new HttpRequestException();
                    if (Delay != null) { Began.TrySetResult(); await Delay.Task; }
                    string[] names = ["清晨的潮汐", "远山", "街角唱片店", "下一站日落", "落日来信", "星河"];
                    result = JsonSerializer.Serialize(new { code = 200, data = new
                    {
                        dailySongs = names.Take(Empty ? 0 : names.Length).Select((name,i) => new
                        {
                            id = i + 101, name, ar = new[]{new {name="Sonny wave"}}, al = new {name="沿海公路",picUrl=""}
                        })
                    } });
                    break;
                case NetEaseProvider.PicksPath:
                    PickRequests++;
                    string[] titles = ["慢慢醒来 · 清晨的第一张唱片", "雨天适合听一整张专辑", "窗外的城市正在入夜", "沿着海岸线回家", "午后的吉他与咖啡", "留给周末的旋律"];
                    result = NoPicks ? """{"code":301}""" : JsonSerializer.Serialize(new
                    {
                        code = 200, recommend = titles.Select((name,i) => new {id=i+71,name,picUrl="",trackCount=8+i})
                    });
                    break;
                case "/api/song/enhance/player/url":
                    GrantRequests++;
                    result = JsonSerializer.Serialize(new { code = 200, data = Enumerable.Range(101, 20).Select(id => new
                    {
                        id, code = id == 102 ? -110 : 200, type = "mp3",url = "https://m1.music.126.net/test",
                        freeTrialInfo = id == 103 ? (object)new { end = 30 } : null
                    }) });
                    break;
                default: throw new InvalidOperationException("unexpected request");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result, Encoding.UTF8, "application/json") };
        }
    }

    static void Parsers()
    {
        using var list = JsonDocument.Parse("""
            {"recommend":[{"id":"1","name":"Morning","picUrl":"https://p1.music.126.net/a.jpg","trackCount":59},
                {"id":1,"name":"duplicate"},{"id":"-3","name":"invalid"},{"id":2,"name":"Evening"}]}
            """);
        var picks = NetEaseProvider.ParsePicks(list.RootElement);
        Check(picks.Count == 2 && picks[0].Total == 59 && picks[0].Cover?.EndsWith("a.jpg")==true &&
            picks[0].Songs.Count==0 && picks[1].Id=="2", "suggestion cards validate identifiers and preserve order");
        using var songs = JsonDocument.Parse("""
            {"data":{"dailySongs":[{"id":901,"name":"First","ar":[{"name":"One"},{"name":"Two"}],"al":{"name":"EP","picUrl":"cover"}},
                {"id":"oops","name":"skip"},{"id":902,"name":"Second"},{"id":901,"name":"First"}]}}
            """);
        var daily = NetEaseProvider.ParseDaily(songs.RootElement,new DateOnly(2026,12,21));
        Check(daily.Id=="daily:20261221" && daily.Songs.Select(x=>x.Id).SequenceEqual(new[]{"901","902","901"}) &&
            daily.Songs.All(x=>x.Cloud && x.Online==null) && daily.Songs[0].Artist=="One / Two" &&
            daily.Songs[0].Album=="EP" && daily.Songs[0].Art=="cover","daily metadata, duplicate positions and unknown availability");
        Check(!NetEaseProvider.RecommendationPath("/api/private") && !NetEaseProvider.RecommendationPath(NetEaseProvider.DailyPath+"/"),
            "allow only exact recommendation paths");
    }

    internal static async Task PublicSite(Widget w)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = stop.Token;
        var scheduler=new RequestScheduler();
        Task<byte[]> Anonymous(string path) => MusicHttp.Public(MusicServices.Net, client =>
            scheduler.ReadJson(client, new Uri("https://music.163.com"+path+"?timestamp="+DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                MusicServices.Net, RequestType.PublicCatalog, ct));
        // An empty anonymous account cannot request personalized data through the app.
        using var guest = new MusicAccount();
        async Task Reject(Func<Task> operation)
        {
            try { await operation(); throw new InvalidOperationException("guest passed gate"); }
            catch(UnauthorizedAccessException) { }
        }
        await Reject(()=>MusicSources.Shared.NetEase.Daily(guest,DateOnly.FromDateTime(DateTime.Today),ct));
        await Reject(()=>MusicSources.Shared.NetEase.Picks(guest,ct));
        Check(!guest.Ready && !guest.Verified, "both anonymous calls stopped before the account browser");
        using var page = new WebAudioChecks.Site();
        await page.Initialize(); await page.Navigate(QQControls.Detail("001AAAA0000001"),ct);
        byte[] input = await Anonymous(NetEaseProvider.DailyPath);
        using var raw = JsonDocument.Parse(input);
        using var data = await page.Project(NetEaseProvider.DailyPath, Encoding.UTF8.GetString(input), ct);
        if (data.RootElement.Str("code") == "200")
        {
            var returned = raw.RootElement.Field("data").Rows("dailySongs").Where(x=>NetEaseProvider.ValidId(x.Str("id"))
                && x.Str("name").Length>0).ToArray();
            var list = NetEaseProvider.ParseDaily(data.RootElement,new DateOnly(2026,12,20));
            Check(list.Songs.Count>0 && list.Songs.Select(x=>x.Id).SequenceEqual(returned.Select(x=>x.Str("id"))) &&
                list.Songs.Any(x=>x.Artist.Length>0 && x.Art?.Length>0) &&
                !data.RootElement.GetRawText().Contains("recommendReasons"),
                $"anonymous production field projection, {list.Songs.Count} ordered tracks, never shown as personal");
        }
        else Check(data.RootElement.Str("code") is "301" or "401", "site now requires sign-in for daily feed");
        byte[] response = await Anonymous(NetEaseProvider.PicksPath);
        using var cards = await page.Project(NetEaseProvider.PicksPath,Encoding.UTF8.GetString(response),ct);
        Check(cards.RootElement.Str("code") is "301" or "401" or "200","official suggestion service reachable without saved credentials");
        const string simulated = """{"code":200,"recommend":[{"id":71,"trackCount":8,"name":"Example","picUrl":"image","creator":{"private":"discard"}}]}""";
        using var projected = await page.Project(NetEaseProvider.PicksPath,simulated,ct);
        Check(NetEaseProvider.ParsePicks(projected.RootElement).Single().Total==8 &&
            !projected.RootElement.GetRawText().Contains("creator"),"suggestion projection accepts catalog fields only");
        Check(!w.IsVisible && w.DesktopHandle == IntPtr.Zero, "no window, profile, client control or personal library writes");
    }

    // Exercise both discovery views against an in-memory account while the
    // endurance player's original local track continues on its own timeline.
    internal static async Task WhilePlaying(Widget w)
    {
        var s = w.F.Shelf;
        var p = w.P;
        var initial = p.Queue ?? throw new InvalidOperationException("missing fixture queue");
        if (!p.Muted || p.Volume != 0 || p.Linked || p.Access.Session != null || w.IsVisible)
            throw new InvalidOperationException("not an isolated player");
        using var session = new MusicAccount(new Session());
        try
        {
            await session.Verify(CancellationToken.None);
            p.Access.Set(session); w.RecommendationAccountChanged();
            s.Open = true; s.Select(); s.Settle();
            await w.LibraryClick(34);
            if (s.Tab != 6 || s.Count != 6 || s.Playable != 4) throw new InvalidOperationException("daily rows");
            _ = ExperienceChecks.Snapshot(w.F);
            await w.LibraryClick(11);
            await w.LibraryClick(36);
            if (!s.Picks || s.Count != 6 || s.Hit(new Point(492,s.Top+s.Start+25))!=101 ||
                p.Queue!=initial || !p.Muted || p.Volume!=0) throw new InvalidOperationException("recommendations disturbed playback");
            _ = ExperienceChecks.Snapshot(w.F);
        }
        finally
        {
            p.Access.Set(null); w.RecommendationAccountChanged();
            s.Open = false; s.Select(); s.Settle();
        }
    }

    internal static async Task Run(Widget w)
    {
        Parsers();
        var root = Path.GetFullPath(Path.Combine(".check","recommendations-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "local.wav");
        using (var stream = new SeaGlass()) WaveFileWriter.CreateWaveFile(path,stream);
        var day = new DateOnly(2026, 12, 20);
        w.RecommendationDay = () => day;
        var f=w.F; var s=f.Shelf; var p=w.P;
        f.Width=570; f.Height=750; f.Wallpaper=null;
        p.SetMuted(true); p.SetVolume(0);
        var local = new Song("清晨的潮汐","Sonny wave","沿海公路","",File:path);
        s.Library.Local.Add(local);
        var original = s.Library.Put(new MixList(MusicServices.Net,"999","收藏歌单",1,[local with { Id="600",Cloud=true }]));
        s.Library.Put(new MixList(MusicServices.QQ,"album:333","另一张唱片",1,[local with { Id="00100Demo00001" }]));
        s.Open = true; s.Fit(0, 600); s.Select(); s.Settle();
        var user = new Session();
        using var session = new MusicAccount(user);
        int picked = 0;
        w.LoadSuggestedList = (item,ct) =>
        {
            picked++;
            var songs = Enumerable.Range(0,item.Total).Select(i=>new Song(i==0?local.Title:"雨后 "+i,local.Artist,
                local.Album,(101+i).ToString(),Online:false,Cloud:true)).ToList();
            return Task.FromResult(item with{Songs=songs});
        };
        void Scene(bool dark, string name)
        {
            f.Cd = f.Dark = dark; f.Motion.Snap(dark,dark);
            f.Measure(new Size(570,750)); f.Arrange(new Rect(0,0,570,750));
            f.InvalidateVisual(); f.UpdateLayout();
            ImportChecks.PanelShot(w,name);
        }
        int At(double x,double y) => w.Hit(new Point(x,s.Top+y));
        async Task Tap(double x, double y, int key)
        {
            var point=new Point(x,s.Top+y);
            if (At(x,y)!=key || VisualTreeHelper.HitTest(f,point)?.VisualHit!=f)
                throw new InvalidOperationException($"discovery target at {x}, {y}: {At(x,y)} expected {key}");
            w.StartControl(key,point);
            await w.FinishControl(point);
        }
        var home = new Shelf { Open = true };
        for (int i = 0; i < 12; i++) home.Library.Lists.Add(original with { Id=(400+i).ToString() });
        home.Positions["tab:0"]=4*Shelf.Row;
        home.RestoreScroll(); home.Settle();
        Check(home.Count==12 && home.Scroll==4*home.RowHeight &&
            home.Hit(new Point(103,home.Top+home.Start+home.View-2))==116, "previous home bookmark still shows the correct fifth row");
        home.Target=home.Limit; home.Remember();
        Check(home.Positions["tab:0"]==7*Shelf.Row,"saved scroll position compatible with original home row units");
        Scene(true, "recommend-home-dark");
        Check(s.View==5*s.RowHeight && At(47,81)==34 && At(224,83)==34 && At(255,80)==35 && At(395,81)==36 &&
            At(64,127)==14 && At(257,127)==15 && At(421,127)==16 && At(108,177)==100 && At(491,225)==103,
            "daily button, separate play, picks, local shortcuts and playlist targets");
        await Tap(115,82,34);
        Check(s.Home && s.Status.Contains("登录") && user.DayRequests==0 && !p.Playing, "guest selection requests login without fetching generic songs");
        await Tap(90,127,14);
        Check(await session.Verify(CancellationToken.None), "fixture login");
        p.Access.Set(session);
        w.RecommendationAccountChanged();
        await w.ContinueRecommendations();
        Check(s.Tab==1 && user.DayRequests==0,"leaving login cancels the pending request");
        p.Access.Set(null); w.RecommendationAccountChanged();
        await w.LibraryClick(11);
        await w.LibraryClick(34);
        p.Access.Set(session); w.RecommendationAccountChanged();
        await w.ContinueRecommendations();
        Check(s.Tab==6 && s.Tracks.Count==6 && s.Playable==4 && s.Tracks[0].File==path &&
            s.Tracks.All(t=>t.Online==null) && !p.Playing && user.DayRequests==1,
            "login resumes browsing, first match local, restricted and preview excluded");
        Check(s.Library.Lists.Count==2 && s.Library.Queue.Count==0,"browsing a daily list writes no user playlist or queue");
        Scene(false,"recommend-daily");
        Check(At(421,34)==37 && At(449,421)==26 && At(489,421)!=17 && At(441,146)==101 &&
            s.Count==6 && s.View==Shelf.Row*5,"daily view has five rows, refresh, queue and no remove action");
        await Tap(85,419,22); Check(s.Count==4 && s.AvailableOnly, "daily available filter");
        await Tap(82,419,22); await Tap(441,146,101);
        Check(s.Library.Liked.Count==0 && s.Favorites.Count==1 && s.Favorites[0].Id=="101" &&
            user.Remote.For(user.User).SetEquals(["101"]),"favorite a daily track in this account only");
        f.NoticeLife=0; s.Status=""; s.Feedback="";
        Scene(false,"recommend-heart");
        await Tap(54,35,11); await Tap(253,81,35);
        p.Access.DiscoveryRights(session, new System.Collections.Generic.Dictionary<string,bool>{{"201",true}},p.Queue?.Original);
        Check(p.Access.Confirmed(new Song("","","","104", Cloud:true)), "opening another recommendation retains current queue rights");
        Check(s.Home && p.Playing && p.Muted && p.CurrentCloud?.Id=="101" && s.PlayingList==s.TodayKey &&
            p.CloudQueue?.Count==4 && user.DayRequests==1 && user.GrantRequests==1, "daily play from home reuses today's selection and skips restrictions");
        await Tap(253,81,35);
        Check(!p.Playing && p.Queue!=null,"daily shortcut pauses without replacing queue");
        var priorQueue=p.Queue;
        await Tap(425,83,36);
        Check(s.Picks && s.Count==6 && s.Suggestions.All(x=>x.Songs.Count==0) && user.PickRequests==1 && picked==0 &&
            p.Queue==priorQueue && !p.Playing, "recommendations fetched lazily without changing playback");
        Scene(true,"recommend-picks");
        Check(At(55,35)==11 && At(433,35)==37 && At(110,145)==100 && At(497,145)==101 &&
            At(91,420)==11 && At(438,420)==26 && w.TrackMenu(0)==null,
            "suggestion list navigation, play and title targets");
        await Tap(156,146,100);
        Check(s.Tab==5 && s.Net && s.Count==8 && s.StoredPick==null && s.Library.Lists.Count==2 && picked==1,
            "suggested playlist opens without importing");
        Scene(false,"recommend-detail");
        await Tap(54,34,11);
        await Tap(495,145,101);
        Check(s.Picks && p.Playing && p.Muted && p.CurrentCloud?.Id=="101" && p.Queue!=priorQueue &&
            s.PlayingList==LibraryViewModel.Key(s.Suggestions[0]) && picked==1, "suggested playlist plays in place");
        await Tap(495,145,101);
        Check(!p.Playing && picked==1 && user.GrantRequests==2,"same suggestion toggles playback directly");
        await Tap(151,145,100);
        await Tap(293,420,38);
        Check(s.Library.Lists.Count==3 && s.Library.Lists.Contains(original) && s.StoredPick!=null &&
            s.Library.Lists[0].Songs[1].Online==false, "explicit add preserves original and excludes session rights");
        await Tap(303,420,38);
        Check(s.Library.Lists.Count==3 && s.Tab==0 && s.List?.Id=="71", "already saved suggestion opens the stored copy once");
        await w.LibraryClick(11);
        await w.LibraryClick(36);
        Check(user.PickRequests==1 && s.Picks, "same-day recommendation shelf reused");
        await w.LibraryKeys(Key.End,ModifierKeys.None); s.Settle();
        Check(s.KeyboardRow==5 && At(100,s.Start+s.View-4)==110, "keyboard end and last visible suggestion");
        await w.LibraryKeys(Key.Enter,ModifierKeys.None);
        Check(s.List?.Id=="76", "keyboard opens the selected playlist");
        await w.LibraryKeys(Key.Back,ModifierKeys.None);
        Check(s.Picks && s.Scroll==s.Limit, "back restores recommendation scroll");
        var last = s.Suggestions;
        user.NoPicks=true;
        await w.LibraryClick(37);
        Check(s.Picks && s.Suggestions==last && p.Queue!=null && s.LoadingPick==0, "recommendation rejection preserves visible choices and queue");
        user.NoPicks=false;
        await w.LibraryClick(37);
        Check(user.PickRequests==3 && s.Suggestions!=last,"manual refresh refetches list");
        await w.LibraryClick(11);
        await w.LibraryClick(34);
        var previous = s.List;
        user.Offline=true;
        await w.LibraryClick(37);
        Check(s.List==previous && s.Count==6 && s.LoadingPick==0,"offline refresh retains prior daily page");
        user.Offline=false; user.Empty=true;
        await w.LibraryClick(37);
        Check(s.List==previous && s.Count==6 && s.LoadingPick==0,"empty response retains prior daily page");
        user.Empty=false;
        var before = user.DayRequests;
        await w.LibraryClick(11);
        day=day.AddDays(1);
        await w.LibraryClick(34);
        Check(s.List?.Id.StartsWith("daily:20261221:")==true && user.DayRequests==before+1 && !p.Playing && p.Queue!=null,
            "next day refresh on demand, paused selection stays put");
        await w.LibraryClick(11); await w.LibraryClick(36);
        Check(user.PickRequests==4 && s.Picks, "recommendation cards update on a new day");
        await w.LibraryClick(11);
        day=day.AddDays(1);
        user.Delay=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed=w.LibraryClick(35);
        await user.Began.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await w.LibraryClick(36);
        user.Delay.SetResult(); await delayed;
        Check(s.Picks && !p.Playing && s.LoadingPick==0, "switching away discards late daily playback");
        user.Delay=null;
        p.Access.Set(null); w.RecommendationAccountChanged();
        Check(s.Home && s.TodayKey==null && s.Suggestions.Count==0 && s.Library.Lists.Count==3 &&
            s.Library.Liked.Count==0 && s.Favorites.Count==0 && !p.Access.Confirmed(new Song("","","","104", Cloud:true)),
            "sign out clears recommendations and grants, personal library preserved");
        await w.LibraryClick(35);
        user.User="70002"; await session.Verify(CancellationToken.None);
        p.Access.Set(session); w.RecommendationAccountChanged();
        await w.ContinueRecommendations();
        Check(p.Playing && p.Muted && s.Home && s.PlayingList==s.TodayKey && user.DayRequests==before+3,
            "other account loads fresh songs after explicit play and login");
        await w.LibraryClick(35);
        var lastKey = s.TodayKey;
        var oldQueue = p.Queue;
        p.Access.Set(null); w.RecommendationAccountChanged();
        user.User="70003"; await session.Verify(CancellationToken.None);
        p.Access.Set(session); w.RecommendationAccountChanged();
        await w.LibraryClick(35);
        Check(p.Playing && s.TodayKey!=lastKey && p.Queue!=oldQueue && user.DayRequests==before+4,
            "different account on the same day never toggles the prior account's queue");
        await w.LibraryClick(35);
        user.Expired = true;
        day=day.AddDays(1);
        await w.LibraryClick(34);
        Check(!p.Access.SignedIn && s.Home && s.TodayKey==null && !p.Playing && user.DayRequests==before+4,
            "expired session cannot surface a generic daily list");
        Check(!w.IsVisible && w.DesktopHandle==IntPtr.Zero && new WindowInteropHelper(w).Handle==IntPtr.Zero,
            "no visible widget, no input automation or client session");
    }
}
