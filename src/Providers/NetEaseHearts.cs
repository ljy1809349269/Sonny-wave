using System.Text;
using System.Text.Json;
using System.Threading;

namespace SonnyWave;

internal interface IHeartTransport
{
    Task<byte[]> RunHeart(MusicAccount.HeartRequest call, CancellationToken ct);
}

internal sealed partial class MusicAccount
{
    internal const int MaxLikes = 50000;
    readonly IHeartTransport? customHearts;
    string heartList = "", heartProfile = "";
    internal string ReviewList => Verified && !Disposed && ProfileKey == heartProfile ? heartList : "";

    internal sealed record HeartRequest(string Profile, string? Track, bool Like)
    {
        internal HeartRequest(string profile) : this(profile, null, false) { }
        internal bool Read => Track == null;
        internal bool Valid => NetEaseProvider.ValidId(Profile) && (Read ? !Like : NetEaseProvider.ValidId(Track!));
    }

    internal bool Matches(HeartRequest call) => call.Valid && Verified && !Disposed && ProfileKey == call.Profile;

    internal async Task<string[]> Hearts(HeartRequest call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Matches(call)) throw new UnauthorizedAccessException();
        if (customHearts != null)
        {
            var response = await customHearts.RunHeart(call, ct);
            ct.ThrowIfCancellationRequested();
            if (!Matches(call)) throw new OperationCanceledException();
            return ParseHearts(response, call);
        }
        // The application never submits a raw form or a playlist modification
        // request. The authenticated website owns its UI and its own submission.
        if (!Ready) throw new UnauthorizedAccessException();
        var answer = await Fetch(new Uri(Site), ct, call);
        ct.ThrowIfCancellationRequested();
        if (!Matches(call)) throw new OperationCanceledException();
        var ids = ParseHearts(Encoding.UTF8.GetBytes(answer), new(call.Profile), out var list);
        heartProfile = call.Profile;
        heartList = list;
        if (call.Read || ids.Contains(call.Track!) == call.Like) return ids;
        if (!NetEaseProvider.ValidId(list)) throw new HeartControlError("没找到当前账号的红心歌单，未修改");
        await UseHeartPage(call, list, ct);
        return [];
    }

    internal static string[] ParseHearts(byte[] data, HeartRequest call) => ParseHearts(data, call, out _);
    static string[] ParseHearts(byte[] data, HeartRequest call, out string list)
    {
        if (!call.Valid || data.Length > 2 * 1024 * 1024) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        string code = root.Str("code");
        if (code is "301" or "401") throw new UnauthorizedAccessException();
        if (code != "200") throw new HeartRefused(code,call.Read);
        if (root.Field("profile").ValueKind != JsonValueKind.Undefined && root.Str("profile") != call.Profile)
            throw new UnauthorizedAccessException();
        list = root.Str("list");
        if (list.Length > 0 && (root.Str("profile") != call.Profile || !NetEaseProvider.ValidId(list)))
            throw new InvalidDataException();
        if (!call.Read) return [];
        var ids = root.Field("ids");
        if (ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() > MaxLikes) throw new InvalidDataException();
        var result = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>(ids.GetArrayLength());
        foreach (var id in ids.EnumerateArray())
        {
            if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) ||
                !NetEaseProvider.ValidId(id.ToString())) throw new InvalidDataException();
            if (result.Add(id.ToString())) ordered.Add(id.ToString());
        }
        return ordered.ToArray();
    }

    // Only read the current user's own special "liked songs" playlist.
    // The existing ID-only view can still be used when playlist details
    // are unavailable, but never supplies a destination for a write.
    internal const string HeartBridge = """
        (async (expected,reply)=>{
          if(location.origin!=='https://music.163.com')return reply(null);
          const valid=x=>typeof x==='string'&&/^[1-9][0-9]{0,18}$/.test(x);
          if(!valid(expected))return reply(null);
          const id=x=>typeof x==='string'||Number.isSafeInteger(x)?String(x):'';
          const ctl=new AbortController(), timeout=setTimeout(()=>ctl.abort(),10500);
          const get=async path=>{
            const r=await fetch(location.origin+path,{method:'GET',mode:'same-origin',credentials:'same-origin',cache:'no-store',redirect:'error',signal:ctl.signal});
            if(!r.ok)return {code:r.status};
            return await r.json();
          };
          const owner=p=>!!p&&id(p.userId??p.creator?.userId)===expected&&
            (p.creator?.userId==null||id(p.creator.userId)===expected)&&Number(p.specialType)===5;
          const denied=v=>[301,401,403,405,429,-460].includes(Number(v?.code));
          try{
            const me=await get('/api/nuser/account/get?timestamp='+Date.now());
            if(Number(me?.code)!==200||id(me?.account?.id||me?.profile?.userId)!==expected)return reply({code:301});
            const mine=await get('/api/user/playlist/?uid='+expected+'&limit=30&offset=0&timestamp='+Date.now());
            if(denied(mine))return reply({code:Number(mine.code)});
            const special=Number(mine?.code)===200&&Array.isArray(mine.playlist)?mine.playlist.filter(owner):[];
            if(special.length===1&&valid(id(special[0].id))){
              const list=id(special[0].id);
              const detail=await get('/api/v6/playlist/detail?id='+list+'&n=1&timestamp='+Date.now());
              if(denied(detail))return reply({code:Number(detail.code)});
              const p=detail?.playlist;
              if(Number(detail?.code)===200&&owner(p)&&id(p.id)===list&&Array.isArray(p.trackIds)&&
                p.trackIds.length<=50000&&p.trackCount!=null&&Number(p.trackCount)===p.trackIds.length){
                const ids=p.trackIds.map(x=>id(x?.id));
                if(ids.every(valid)&&new Set(ids).size===ids.length)
                  return reply({code:200,profile:expected,list,ids});
              }
            }
            const v=await get('/api/song/like/get?uid='+expected+'&timestamp='+Date.now());
            if(Number(v?.code)!==200)return reply({code:Number(v?.code)});
            if(!Array.isArray(v.ids)||v.ids.length>50000)return reply(null);
            const ids=v.ids.map(id);
            if(!ids.every(valid))return reply(null);
            return reply({code:200,profile:expected,ids});
          }catch{return reply(null)}finally{clearTimeout(timeout)}
        })
        """;

    static string HeartScript(HeartRequest call, string ticket) => $$"""
        (()=>{
          if(location.origin!=='https://music.163.com')return false;
          const ticket={{JsonSerializer.Serialize(ticket)}};
          const reply=result=>window.chrome.webview.postMessage({ticket,result});
          {{HeartBridge}}({{JsonSerializer.Serialize(call.Profile)}},reply);
          return true;
        })()
        """;
}

internal sealed class HeartControlError(string notice) : Exception
{
    internal string Notice => notice;
}

internal sealed class HeartRefused(string code, bool reading) : Exception
{
    internal string Notice => code switch
    {
        "403" => "网易云未授权本次操作，请核对账号",
        "-460" => reading ? "网易云暂未允许读取红心，已保留原状态" : "网易云未接受这次修改，请在手机上确认",
        "429" or "405" => "操作过于频繁，请稍后再试",
        _ => reading ? "未能读取网易云红心，请稍后刷新" : "网易云未确认这次修改，请在手机上核对"
    };
}
