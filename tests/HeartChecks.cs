using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using SonnyWave;

internal static class HeartChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }

    internal sealed class Remote
    {
        readonly Dictionary<string,HashSet<string>> byUser = [];
        internal HashSet<string> For(string user)
        {
            if (!byUser.TryGetValue(user, out var songs)) byUser.Add(user, songs = []);
            return songs;
        }
        internal int Reads, Attempts;
        internal bool Reject, Ignore, LostReply, BadRead, Offline, OneEmpty;
        internal TaskCompletionSource? HoldRead, HoldWrite;
        internal readonly List<(string Profile,string Id,bool Like)> Writes = [];
        static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value);
        internal async Task<byte[]> Respond(MusicAccount.HeartRequest call, string user, bool expired, CancellationToken ct)
        {
            if (expired || !call.Valid || call.Profile != user) return Json(new {code=301});
            var ids = For(user);
            if (call.Read)
            {
                Reads++;
                var result = ids.ToArray();
                if (HoldRead != null) await HoldRead.Task;
                if (Offline) throw new HttpRequestException("offline");
                if (BadRead) return Json(new {code=200});
                if (OneEmpty) { OneEmpty=false; return Json(new {code=200,ids=Array.Empty<string>()}); }
                return Json(new {code=200,ids=result,profile=user});
            }
            Attempts++;
            if (call.Track == null || !NetEaseProvider.ValidId(call.Track)) throw new InvalidOperationException("not one song");
            if (HoldWrite != null) await HoldWrite.Task;
            ct.ThrowIfCancellationRequested();
            if (Reject) return Json(new { code=-460 });
            bool like = call.Like;
            Writes.Add((user,call.Track,like));
            if (!Ignore)
            {
                if (like) ids.Add(call.Track); else ids.Remove(call.Track);
            }
            if (LostReply) throw new HttpRequestException("dropped response");
            return Json(new {code=200,profile=user});
        }
    }

    static async Task Eventually(Func<bool> ready)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(8,limit.Token);
    }

    static void Parsing()
    {
        var source = new MusicAccount.HeartRequest("70001");
        string[] Parse(string data) => MusicAccount.ParseHearts(Encoding.UTF8.GetBytes(data),source);
        Check(Parse("""{"code":200,"ids":[125,"701",125]}""").SequenceEqual(["125","701"]),
            "exact IDs with stable order, deduplicated");
        foreach (var body in new []{"""{"code":200}""","""{"code":200,"ids":null}""",
            """{"code":200,"ids":["1","bad"]}""", """{"code":200,"ids":[{}]}""", """{"code":200,"ids":[1.1]}""",
            """{"code":200,"profile":"70002","ids":[]}""", """{"code":301}""","""{"code":-460}"""})
        {
            try { Parse(body); throw new InvalidOperationException("untrusted response accepted"); }
            catch(Exception ex) when(ex is UnauthorizedAccessException or InvalidDataException or HeartRefused) {}
        }
        Check(!new MusicAccount.HeartRequest("0","123",true).Valid &&
              !new MusicAccount.HeartRequest("70001","1,2",true).Valid &&
              !new MusicAccount.HeartRequest("70001","0",true).Valid &&
              !new MusicAccount.HeartRequest("70001","1&like=false",true).Valid,
              "no injected, zero, batch or missing-account IDs, malformed lists rejected");
    }

    internal static async Task Run(Widget w)
    {
        Parsing();
        var s = w.F.Shelf;
        Directory.CreateDirectory(".check");
        void Render(bool dark)
        {
            var f = w.F;
            f.Width=570; f.Height=750; f.Wallpaper=null;
            f.Dark=dark; f.Cd=false; f.Motion.Snap(false,dark);
            f.Measure(new Size(570,750)); f.Arrange(new Rect(0,0,570,750));
            f.NoticeLife=0; s.Feedback=""; s.Status=""; s.Settle();
            f.InvalidateVisual();f.UpdateLayout();
            ImportChecks.PanelShot(w, dark?"heart-library-dark":"heart-library");
        }
        var access=w.P.Access;
        var user=new RecommendationChecks.Session();
        using var account=new MusicAccount(user);
        var server=user.Remote;
        var current=server.For(user.User);
        var original=Enumerable.Range(1,3564).Select(i=>i.ToString()).ToHashSet();
        current.UnionWith(original);
        var local=new Song("本机收藏","测试","本机","",File:"sample.wav");
        var old=new Song("仅保留在本机","测试","单曲","9001",Cloud:true);
        var qq=new Song("QQ 收藏","测试","单曲","00100Demo00001");
        var one=new Song("未寄出的明信片","Sonny wave","沿途风景","1",Cloud:true);
        var fresh=one with{Id="5001",Title="新发现",File="matched.wav"};
        s.Library.Liked=[old,local];
        var initial=s.Library.Liked.ToArray();
        var sample=new MixList(MusicServices.Net,"8","测试",5,[one,fresh,qq,old,fresh]);
        s.Library.Lists=[sample];
        s.Fit(0,600);s.Open=true;s.Select(0,sample);s.Settle();
        Check(await account.Verify(CancellationToken.None),"verified isolated account");
        access.Set(account);
        var source=access.Hearts;
        await w.RefreshHearts(true);
        Check(source.Count == 3564 && server.Attempts==0 && current.SetEquals(original) &&
            s.Liked(one) && !s.Liked(old) && s.Library.Liked.SequenceEqual(initial),
            "first sync reads 3564 cloud hearts, absolutely no upload or deletion");
        Check(s.FavoriteCount==3566 && s.Favorites.Count==3,"home counter includes all account hearts before loading any missing titles");
        Check(!old.SameFavorite(local with {File="same"}) &&
              !one.SameFavorite(qq with {File="matched.wav"}) && !fresh.SameFavorite(local with {File="matched.wav"}),
              "a local file match cannot remove favorites from another source");
        Check(s.HeartMenu(one)=="取消网易云喜欢" && s.HeartMenu(fresh)=="加入网易云喜欢" &&
            s.HeartMenu(qq)=="收藏","menu and song hearts follow the right source");
        int reviews=0;
        w.ReviewHeartPage=(song,liked)=>{if (song==one && liked) reviews++;};
        MenuItem Review() => w.TrackMenu(0)!.Items.OfType<MenuItem>().Single(x=>Equals(x.Header,"官网核对红心…"));
        void SelectReview(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
        SelectReview(Review());
        Check(reviews==1 && server.Attempts==0 && current.SetEquals(original),"manual verification menu opens the exact song without writing");
        await w.LibraryClick(UiKey.Extra(0));
        Check(!s.Liked(one) && current.Count==3563 &&
            server.Writes.SequenceEqual([(user.User,"1",false)]) &&
            current.SetEquals(original.Except(["1"])) && s.Library.Liked.SequenceEqual(initial),
            "remove one exact ID, the other 3563 hearts and every local favorite remain unchanged");
        s.KeyboardRow=0;
        await w.LibraryKeys(Key.H,ModifierKeys.Control);
        Check(s.Liked(one) && current.SetEquals(original) && server.Attempts==2,"keyboard restores one heart, all 3564 match");
        await w.LibraryKeys(Key.H,ModifierKeys.Control,repeat:true);
        var twice=new Point(441,s.Top+s.Slide+147);
        w.StartControl(UiKey.Extra(0),twice,clickCount:2);
        await w.FinishControl(twice);
        Check(s.Liked(one) && current.SetEquals(original) && server.Attempts==2,
            "holding Ctrl+H or double clicking cannot repeatedly remove favorites");
        server.OneEmpty=true;
        await w.RefreshHearts(true);
        Check(source.Count==3564 && s.Liked(one) && server.Attempts==2,"an anomalous empty reply never causes reconciliation writes");
        current.Add(fresh.Id); current.Remove(one.Id);
        await w.RefreshHearts(true);
        Check(!s.Liked(one) && s.Liked(fresh) && s.Liked(sample.Songs[4]) && server.Attempts==2,
            "phone changes reflected on duplicate song occurrences without a write");
        var pos=new Point(441,s.Top+s.Slide+147);
        Check(w.Hit(pos)==UiKey.Extra(0),"real list heart location");
        w.StartControl(UiKey.Extra(0),pos);
        current.Add(one.Id);
        await w.RefreshHearts(true);
        await w.FinishControl(pos);
        Check(server.Attempts==2 && current.Contains(one.Id),"changed heart between press and release cannot remove a remote favorite");
        await w.LibraryClick(UiKey.Extra(2));
        Check(s.Liked(qq) && server.Attempts==2,"QQ action stays local");
        await w.LibraryClick(UiKey.Extra(2));
        Check(!s.Liked(qq) && s.Library.Liked.SequenceEqual(initial),"original local order preserved");

        server.HoldWrite=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first=w.LibraryClick(UiKey.Extra(1));
        await Eventually(()=>server.Attempts==3);
        await w.LibraryClick(UiKey.Extra(1));
        Check(server.Attempts==3 && s.HeartBusy(fresh) && s.Liked(fresh),"pending click is coalesced, no optimistic success");
        server.HoldWrite.SetResult();await first;server.HoldWrite=null;
        Check(!s.Liked(fresh) && !s.HeartBusy(fresh) && current.SetEquals(original),"confirmed removal and original account preserved");
        server.Reject=true;
        await w.LibraryClick(UiKey.Extra(0));
        Check(s.Liked(one) && source.Error.Length>0 && current.SetEquals(original),"provider rejection retains all hearts");
        server.Reject=false;server.Ignore=true;
        await w.LibraryClick(UiKey.Extra(0));
        Check(s.Liked(one) && source.Error.Length>0 && current.SetEquals(original),"success code without readback does not change a heart");
        server.Ignore=false;server.LostReply=true;
        int attempts=server.Attempts;
        await w.LibraryClick(UiKey.Extra(1));
        Check(s.Liked(fresh) && source.Error=="" && server.Attempts==attempts+1,"lost write response confirmed by readback, no POST replay");
        server.LostReply=false;
        server.Offline=true;
        await w.RefreshHearts(true);
        Check(source.Error.Length>0 && s.Liked(one) && s.Liked(fresh),"offline read preserves last confirmed snapshot");
        attempts=server.Attempts;
        await w.LibraryClick(UiKey.Extra(1));
        Check(server.Attempts==attempts && s.Liked(fresh),"no background writes while readback cannot be checked");
        server.Offline=false; server.BadRead=true;
        await w.RefreshHearts(true);
        Check(source.Count==3565 && s.Library.Liked.SequenceEqual(initial),"missing IDs are not a signal to clear");
        server.BadRead=false;
        await w.RefreshHearts(true);

        string[] titles=["星光寄语","沿海公路","暮色来信","黑胶与晚风","蓝色清晨","银河电台"];
        var secondPage=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int pages=0;
        w.LoadHeartTitles=async (ids,ct)=>
        {
            if (++pages==2) await secondPage.Task.WaitAsync(ct);
            return ids.Select((id,i)=>one with{
                Id=id,Title=titles[i%titles.Length],Artist="Sonny wave",Album="无人岛电台"}).ToList();
        };
        await w.LibraryClick(UiKey.Liked);
        await Eventually(()=>pages==2);
        Check(s.Count>=160 && s.Count<3567 && s.FavoriteCount==3567 && source.Missing>0,
            "first 160 titles are available without waiting for the entire account");
        secondPage.SetResult();
        await Eventually(()=>s.Count==3567);
        Render(false);Render(true);
        Check(w.Hit(new Point(289,s.Top+s.Slide+27))==UiKey.Refresh && w.Hit(new Point(430,s.Top+s.Slide+27))==UiKey.MatchFolder,
            "refresh hearts and folder matching are separate live buttons");
        int manual=server.Reads;
        await w.LibraryClick(UiKey.Refresh);
        Check(server.Reads==manual+1 && attempts==server.Attempts,"manual favorite refresh is read-only");
        Check(s.Tracks.Any(x=>x.Id==fresh.Id) && s.Tracks.Contains(local) && s.Tracks.Contains(old) &&
            s.Library.Liked.SequenceEqual(initial) && s.Tracks.Count(x=>x.Id==fresh.Id)==1,
            "combined view has all cloud tracks plus legacy favorites, no persisted cloud copy");
        s.Select(0,sample);
        var staleReview=Review();
        server.HoldRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=server.Reads;
        var late=w.RefreshHearts(true);
        await Eventually(()=>server.Reads>reads);
        access.Set(null);
        user.User="70002";
        await account.Verify(CancellationToken.None);
        access.Set(account);
        SelectReview(staleReview);
        Check(reviews==1 && server.Attempts==attempts,"review menu cannot switch to a new account");
        server.HoldRead.SetResult();
        await late;
        server.HoldRead=null;
        server.BadRead=true;
        await w.RefreshHearts(true);
        Check(!source.Loaded && s.HeartMenu(fresh)=="核对网易云红心" && server.Attempts==attempts,
            "first incomplete load leaves the cloud state unknown, not an empty list");
        server.BadRead=false;
        var retry=new Point(441,s.Top+s.Slide+147);
        w.StartControl(UiKey.Extra(0),retry);
        await w.LibraryClick(UiKey.Extra(1));
        await w.FinishControl(retry);
        Check(source.Loaded && server.Attempts==attempts && server.For("70002").Count==0,
            "click on unknown status and a press spanning the read can only refresh");
        await w.RefreshHearts(true);
        Check(!s.Liked(one) && s.Favorites.SequenceEqual(initial) && source.Count==0 &&
            server.For("70002").Count==0 && server.Attempts==attempts,"old responses cannot enter another account, empty account cannot erase local favorites");
        server.HoldWrite=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var a=w.LibraryClick(UiKey.Extra(0));
        await Eventually(()=>server.Attempts>attempts);
        var b=w.LibraryClick(UiKey.Extra(1));
        Check(s.HeartBusy(one) && s.HeartBusy(fresh) && server.Attempts==attempts+1,
            "distinct pending hearts are serialized and target specific rows");
        server.HoldWrite.SetResult();
        await Task.WhenAll(a,b);server.HoldWrite=null;
        Check(server.For("70002").SetEquals(["1","5001"]) && server.Attempts==attempts+2 &&
              s.Liked(one) && s.Liked(fresh) && s.Library.Liked.SequenceEqual(initial),
              "both additions confirmed, untouched songs and original local order preserved");
        attempts=server.Attempts;
        server.HoldWrite=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=w.LibraryClick(UiKey.Extra(1));
        await Eventually(()=>server.Attempts>attempts);
        access.Set(null);
        server.HoldWrite.SetResult();await pending;
        Check(server.For("70002").SetEquals(["1","5001"]) && !source.Connected && s.Liked(old) &&
            s.Library.Liked.SequenceEqual(initial) && !w.P.Playing,"sign-out cancels a delayed action without overwriting local state");
        await BrowserProjection();
    }

    static async Task BrowserProjection()
    {
        using var site = new WebAudioChecks.Site();
        await site.Initialize();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await site.Navigate(QQControls.Detail("001AAAA0000001"), limit.Token);
        // Read and action adapters run against a local DOM with no live user.
        // Every fetch must be a same-origin GET. Only the site's controls may
        // perform the intended edit when activated in the real application.
        var script = $$$"""
            (()=>{
              window.heartResults=null;
              const location={origin:'https://music.163.com'};
              const events=[];
              let current='70001',phase='normal',reads=0;
              const fetch=async(url,opt)=>{
                if(new URL(url).origin!=='https://music.163.com'||opt.mode!=='same-origin')throw new Error('wrong origin');
                if(opt.credentials!=='same-origin'||opt.redirect!=='error'||opt.cache!=='no-store'||opt.method!=='GET'||opt.body)
                  throw new Error('unsafe request');
                const path=url.slice(location.origin.length);
                const ok=value=>({ok:true,json:async()=>value});
                const list={id:910,userId:70001,creator:{userId:70001},specialType:5};
                if(path.startsWith('/api/nuser/account/get?'))return ok({code:200,profile:{userId:current}});
                if(path.startsWith('/api/user/playlist/?uid=70001&')){
                  if(phase==='denied')return ok({code:-460});
                  return ok({code:200,playlist:[{id:9,name:'我喜欢的音乐',specialType:0,userId:70001},
                    {...list,id:810,userId:70002},list,...phase==='ambiguous'?[list]:[]]});
                }
                if(path.startsWith('/api/v6/playlist/detail?id=910&')){
                  reads++;
                  return ok({code:200,playlist:{...list,trackCount:phase==='partial'?10:2,
                    trackIds:[{id:7},{id:'8'}],ignored:'masked'}});
                }
                if(path.startsWith('/api/song/like/get?uid=70001&timestamp='))return ok({code:200,ids:[7,8],ignored:'masked'});
                throw new Error('unexpected endpoint');
              };
              const run={{{MusicAccount.HeartBridge}}};
              const reply=value=>events.push(value);
              (async()=>{
                await run(current,reply);
                phase='partial';await run(current,reply);
                phase='ambiguous';await run(current,reply);
                phase='denied';await run(current,reply);
                await run('1,2',reply);
                current='70002';await run('70001',reply);
                location.origin='https://example.invalid';
                await run(current,reply);
                window.heartResults={events,reads};
              })();
              return true;
            })()
            """;
        Check(await site.Browser.ExecuteScriptAsync(script)=="true","heart browser fixture initialized");
        string json;
        do {
            await Task.Delay(25,limit.Token);
            json=await site.Browser.ExecuteScriptAsync("window.heartResults");
        } while(json=="null");
        using var data=JsonDocument.Parse(json);
        var root=data.RootElement;
        var events=root.Field("events");
        Check(root.Str("reads")=="2" && events.GetArrayLength()==7 &&
            events[0].Field("ids")[0].GetString()=="7" && events[0].Field("ids")[1].GetString()=="8" &&
            events[0].Str("list")=="910" && events[1].Str("list")=="" && events[2].Str("list")=="" &&
            events[3].Str("code")=="-460" && events[4].ValueKind==JsonValueKind.Null &&
            events[5].Str("code")=="301" && events[6].ValueKind==JsonValueKind.Null &&
            !json.Contains("masked"),"WebView2 read-only list discovery, wrong account, same-name decoy, partial lists and explicit refusal");

        var page = $$$"""
            (()=>{
              const control={{{MusicAccount.HeartControl}}};
              const root=document.createElement('div'),doc=document.createElement('div');
              document.body.append(root,doc);
              try{
                const w={document:root,location:new URL('https://music.163.com/')};
                const query=root.querySelector.bind(root);
                root.querySelector=s=>s==='iframe#g_iframe'?{contentDocument:doc}:query(s);
                const hits=[],states=[];
                const step=(name,id='11',list='910')=>states.push(control(w,name,id,list));
                doc.body=doc;
                doc.location=new URL('https://music.163.com/song?id=11');
                doc.innerHTML='<a data-res-type="18" data-res-action="fav" data-res-id="11"><i>收藏</i></a>';
                doc.firstChild.onclick=()=>hits.push('open');
                step('goAdd');step('inspect');step('open','21');step('open');
                root.innerHTML='<div class="m-favgd"><ul>'+
                  ['3','910'].map(x=>'<li data-id="'+x+'"><div class="item"><p class="name">我喜欢的音乐</p></div></li>').join('')+'</ul></div>';
                for(const el of root.querySelectorAll('li'))el.onclick=()=>hits.push(el.dataset.id);
                step('choose','11','999');step('choose');
                const special=root.querySelector('li[data-id="910"]');
                special.className='dis';step('choose');
                special.parentNode.append(special.cloneNode(true));step('choose');
                root.innerHTML='';
                doc.location=new URL('https://music.163.com/my/');
                doc.innerHTML='<a data-res-type="13" data-res-id="910" data-res-action="play">播放</a>'+
                   '<table class="m-table"><tbody><tr><td><a href="/song?id=11">同名歌曲</a>'+
                   '<span class="icn-del" title="删除" data-res-id="11" data-res-type="18" data-res-action="delete">删除</span></td></tr></tbody></table>';
                doc.querySelector('span').onclick=()=>hits.push('delete-11');
                step('goRemove');step('remove','11','900');step('remove','12');step('remove');
                root.innerHTML='<div class="m-layer"><p>确认删除此歌单？</p><a data-action="ok">删除</a><a data-action="cancel">取消</a></div>';
                root.querySelector('a').onclick=()=>hits.push('accepted');
                step('confirm');
                root.querySelector('p').textContent='确认删除这首歌曲？';step('confirm');
                w.location=new URL('https://example.invalid/');step('remove');
                return {hits,states};
              }finally{root.remove();doc.remove()}
            })()
            """;
        using var result=JsonDocument.Parse(await site.Browser.ExecuteScriptAsync(page));
        string[] expected=["routed","found","wait","opened","missing","sent","full","missing",
            "routed","wait","wait","removed","ambiguous","sent","invalid"];
        var outcome=result.RootElement;
        if (outcome.ValueKind!=JsonValueKind.Object ||
            !outcome.Rows("states").Select(v=>v.GetString()).SequenceEqual(expected) ||
            !outcome.Rows("hits").Select(v=>v.GetString()).SequenceEqual(["open","910","delete-11","accepted"]))
            throw new InvalidOperationException("Unexpected local states: "+outcome.GetRawText());
        Check(true,"official page controls pick only the verified playlist and song, no generic confirmation or playlist deletion");
    }
}
