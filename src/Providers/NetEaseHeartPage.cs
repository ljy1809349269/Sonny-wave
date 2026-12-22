using System.Text.Json;
using System.Threading;

namespace SonnyWave;

internal sealed partial class MusicAccount
{
    // Use the service's own page and collection chooser. Only the exact song
    // on the exact page is eligible. A name, a row number or a first playlist
    // is never enough to authorize a change.
    internal const string HeartControl = """
        ((w,step,song,list)=>{
          const origin='https://music.163.com';
          const valid=x=>typeof x==='string'&&/^[1-9][0-9]{0,18}$/.test(x);
          if(w.location.origin!==origin||!valid(song)||!valid(list))return 'invalid';
          const root=w.document;
          const visible=el=>!!el&&!!el.getClientRects().length&&el.ownerDocument.defaultView.getComputedStyle(el).visibility==='visible';
          const text=el=>(el?.textContent||'').replace(/\s/g,'');
          const all=(doc,selector)=>Array.from(doc.querySelectorAll(selector));
          const unique=(doc,q,filter=visible)=>{
            const rows=all(doc,q).filter(filter);
            return rows.length===1?rows[0]:null;
          };
          const frame=root.querySelector('iframe#g_iframe');
          if(!frame)return 'wait';
          const add='/song?id='+song, remove='/my/m/music/playlist?id='+list;
          if(step==='goAdd'||step==='goRemove'){
            const route=step==='goAdd'?add:remove;
            if(w.location.hash!=='#'+route)w.location.hash=route;
            return 'routed';
          }
          let doc;
          try{doc=frame.contentDocument}catch{return 'wait'}
          if(!doc||!doc.body||doc.location.origin!==origin)return 'wait';
          const page=new URL(doc.location.href);
          const is=(p,id)=>page.pathname.replace(/\/$/,'')===p&&page.searchParams.getAll('id').length===1&&page.searchParams.get('id')===id;
          const exactSong=is('/song',song)&&w.location.hash==='#'+add;
          const docs=[doc,root];
          if(step==='inspect'||step==='open'){
            if(!exactSong)return 'wait';
            const fav=unique(doc,'a[data-res-action="fav"][data-res-type="18"][data-res-id="'+song+'"]',
              el=>visible(el)&&text(el)==='收藏'&&!el.matches('.dis,.disabled,[disabled],[aria-disabled=true]'));
            if(!fav)return 'wait';
            if(step==='inspect')return 'found';
            if(docs.some(d=>all(d,'.m-favgd').some(visible)))return 'ambiguous';
            fav.click();
            return 'opened';
          }
          if(step==='choose'){
            if(!exactSong)return 'invalid';
            const pickers=docs.flatMap(d=>all(d,'.m-favgd')).filter(visible);
            if(!pickers.length)return 'wait';
            if(pickers.length!==1)return 'ambiguous';
            const box=pickers[0];
            const playlists=all(box,'li[data-id]').filter(visible);
            if(!playlists.length)return 'wait';
            const items=playlists.filter(el=>el.getAttribute('data-id')===list);
            if(items.length!==1)return 'missing';
            const item=items[0];
            if(item.matches('.dis,.disabled,[disabled],[aria-disabled=true]')||item.querySelector('.limit'))return 'full';
            const label=unique(item,'.item .name');
            if(!label)return 'ambiguous';
            label.click();
            return 'sent';
          }
          const toList=w.location.hash==='#'+remove;
          const listPage=toList&&(is('/my/m/music/playlist',list)||(/^\/my\/?$/.test(page.pathname)&&
             (!page.searchParams.has('id')||page.searchParams.get('id')===list)));
          const dialogs=()=>docs.flatMap(d=>all(d,'.m-layer,.m-layer-1,[role=dialog]')).filter(visible);
          // Only act on a track-level remove button inside a verified list.
          // Neither a playlist removal link nor the web player's own queue qualifies.
          if(step==='remove'){
            if(!listPage)return 'wait';
            if(dialogs().length)return 'ambiguous';
            const owner=all(doc,'a[data-res-id="'+list+'"][data-res-type="13"][data-res-action="play"],'+
              '[data-key="track_playlist-'+list+'"],[data-key="track_playlist-'+list+'-0"],'+
              'li.z-selected[data-id="'+list+'"],li.z-slt[data-id="'+list+'"]');
            if(!owner.some(visible))return 'wait';
            const selector='table.m-table tbody tr span.icn-del[data-res-action="delete"]'+
              '[data-res-type="18"][data-res-id="'+song+'"][title="删除"]';
            const actions=all(doc,selector).filter(el=>{
              const row=el.closest('tr');
              if(!visible(row)||el.matches('.dis,.disabled,[disabled],[aria-disabled=true]'))return false;
              const links=all(row,'a[href]').filter(a=>{
                const u=new URL(a.getAttribute('href'),origin);
                return u.origin===origin&&u.pathname==='/song'&&u.searchParams.getAll('id').length===1&&u.searchParams.get('id')===song;
              });
              return links.length>0;
            });
            if(!actions.length)return 'wait';
            if(actions.length!==1)return 'ambiguous';
            actions[0].click();
            return 'removed';
          }
          if(step==='confirm'){
            if(!listPage)return 'invalid';
            const boxes=dialogs();
            if(!boxes.length)return 'wait';
            if(boxes.length!==1)return 'ambiguous';
            const box=boxes[0],message=text(box);
            // Strictly limited to an explicit confirmation for one song in
            // this flow. Never accept a generic alert, login or list deletion.
            if(!/(确定|确认|是否).{0,9}(删除|移除|移出)(该|此|这首|这支)?(歌曲|单曲|音乐)/.test(message)||
               /(删除歌单|删除此歌单|全部|所有|清空|批量|多首|登录|验证|同意|本地文件)/.test(message))return 'ambiguous';
            const ok=unique(box,'[data-action="ok"]'),cancel=unique(box,'[data-action="cancel"]');
            if(!ok||!cancel||!['删除','移除','确认','确定'].includes(text(ok))||text(cancel)!=='取消')return 'ambiguous';
            ok.click();
            return 'sent';
          }
          return 'invalid';
        })
        """;
    internal static string HeartReviewCommand(string route) => $$"""
        (()=>{
          if(location.origin!=='https://music.163.com')return false;
          const route={{JsonSerializer.Serialize(route)}};
          if(!/^\/(?:my\/|(?:song|my\/m\/music\/playlist)\?id=[1-9][0-9]{0,18})$/.test(route))return false;
          location.hash=route;
          return true;
        })()
        """;
    internal static string HeartPageCommand(string step, string song, string list) =>
        HeartControl + "(window," + JsonSerializer.Serialize(step) + "," +
        JsonSerializer.Serialize(song) + "," + JsonSerializer.Serialize(list) + ")";

    async Task UseHeartPage(HeartRequest call, string list, CancellationToken ct)
    {
        void EnsureCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (call.Read || !Matches(call) || !Trusted(Browser.CoreWebView2.Source)) throw new UnauthorizedAccessException();
        }
        async Task VerifyOwner()
        {
            EnsureCurrent();
            var url = new Uri(Site + "api/nuser/account/get?timestamp=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            using var data = JsonDocument.Parse(await Fetch(url, ct));
            EnsureCurrent();
            if (data.RootElement.Str("code") != "200" || data.RootElement.Str("profile") != call.Profile)
                throw new UnauthorizedAccessException();
        }
        // One invocation can either report "wait" without a click, or perform
        // precisely one stage. Once a click is attempted, never replay it.
        async Task<bool> Stage(string action, string success, int seconds)
        {
            long end = Environment.TickCount64 + seconds * 1000;
            do
            {
                EnsureCurrent();
                var result = await Browser.ExecuteScriptAsync(HeartPageCommand(action, call.Track!, list)).WaitAsync(ct);
                EnsureCurrent();
                if (result == JsonSerializer.Serialize(success)) return true;
                if (result == "\"full\"") throw new HeartControlError("网易云红心歌单已满，未添加");
                if (result == "\"missing\"") throw new HeartControlError("官网未显示你的红心歌单，未添加");
                if (result != "\"wait\"")
                    throw new HeartControlError("官网需要确认，请在网易云核对这首歌");
                await Task.Delay(140, ct);
            } while (Environment.TickCount64 < end);
            return false;
        }

        EnsureCurrent();
        if (!await Stage(call.Like ? "goAdd" : "goRemove", "routed", 3))
            throw new HeartControlError("未能打开网易云收藏页，请稍后再试");
        if (call.Like)
        {
            if (!await Stage("open", "opened", 7))
                throw new HeartControlError("官网未显示这首歌的收藏按钮，未添加");
            await VerifyOwner();
            if (!await Stage("choose", "sent", 5))
                throw new HeartControlError("官网未打开收藏列表，请在网易云核对");
        }
        else
        {
            await VerifyOwner();
            if (!await Stage("remove", "removed", 9))
                throw new HeartControlError("官网未定位到这首歌，未取消喜欢");
            // Some versions remove immediately. Only an explicit single-song
            // prompt that appeared for this click can be confirmed here.
            await VerifyOwner();
            await Stage("confirm", "sent", 2);
        }
    }
}
