using System.Text.Json;

namespace SonnyWave;

// Only the public controls of the QQ Music website are used. The login frame and
// playback URLs stay in WebView2. Never transfer scripts or account details to logs.
internal sealed record QQPageState(
    bool Guest = false, bool Signed = false, bool Login = false, bool Detail = false, bool Player = false,
    bool Playing = false, bool Trial = false, bool Blocked = false, string Mid = "", double Seconds = 0,
    double Duration = 0, bool Done = false, double Volume = -1);

internal static class QQControls
{
    internal const string Home = "https://y.qq.com/n/ryqq_v2/index";
    internal static string Detail(string mid) => MusicServices.QQMid(mid)
        ? "https://y.qq.com/n/ryqq_v2/songDetail/" + mid : throw new InvalidDataException();
    internal static bool Trusted(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == "https" && u.UserInfo.Length == 0 &&
        u.IdnHost == "y.qq.com" && u.IsDefaultPort;

    internal static string Script(string action, double fraction = 0)
    {
        var command = JsonSerializer.Serialize(new { action, value = double.IsFinite(fraction) ? Clamp(fraction, 0, 1) : 0 });
        return ScriptBody + "(" + command + ")";
    }

    // The detail page hands off to the site's player on the same origin. An
    // unexpected page, missing control or different track is never a success.
    internal const string ScriptBody = """
    (({action,value})=>{
      if(location.origin!=='https://y.qq.com')return null;
      const q=s=>document.querySelector(s);
      const visible=e=>!!e && e.getBoundingClientRect().height>0 && getComputedStyle(e).visibility!=='hidden';
      const link=[...document.querySelectorAll('.top_login__link,.player_login__link')].find(e=>visible(e)&&e.innerText.trim()==='登录');
      const login=visible(q('.login-box'));
      const boxes=[...document.querySelectorAll('.yqq-dialog,.mod_popup,.mod_tip,.popup')].filter(visible);
      const message=boxes.map(x=>x.innerText||'').join(' ');
      const trial=/试听|试播|仅播放.{0,5}秒/.test(message);
      const blocked=/版权|付费后|购买后|暂无音源|暂[时不]*[无法能支持]*播放|仅支持客户端|仅限客户端|开通会员|数字专辑|会员专享|请使用客户端/.test(message);
      const detail=q('.mod_btn_green__icon_play')?.closest('a,button');
      const play=q('.btn_big_play');
      const playing=!!play && (/--pause/.test(play.className)||play.title?.includes('暂停')||play.getAttribute('aria-label')==='暂停'||play.textContent.trim()==='暂停');
      const current=q('.player_music__info a[href*="/songDetail/"],.player_music__info a[href*="/song/"]');
      const mid=(current?.getAttribute('href')||'').match(/\/(?:songDetail|song)\/([A-Za-z0-9]{14})(?:[/?#.]|$)/)?.[1]||'';
      const clock=(q('.player_music__time')?.innerText||'').match(/(?:\d+:)?\d+:\d+/g)||[];
      const seconds=s=>(s||'').split(':').reduce((a,b)=>a*60+Number(b),0);
      const voice=q('.player_voice .player_progress__inner');
      const volume=voice?.getBoundingClientRect().width>0?
         (voice.querySelector('.player_progress__play')?.getBoundingClientRect().width||0)/voice.getBoundingClientRect().width:-1;
      const signed=!link&&!login&&([...document.querySelectorAll('.mod_top_login img,.mod_player_login img,.top_login__user,.player_login__user,.top_login__cover,.player_login__cover')].some(visible)||
        [...document.querySelectorAll('.mod_top_login a,.mod_player_login a')].some(e=>e.textContent.trim()==='退出登录'));
      let done=false;
      const click=e=>{if(visible(e)){e.click();done=true}};
      if(action==='login'&&!login)click(link);
      if(action==='select'&&!login)click(detail);
      if(action==='play'&&!playing&&!login&&!blocked&&!trial)click(play);
      if(action==='pause'&&playing)click(play);
      if(action==='seek'||action==='volume'){
        const el=action==='volume'?voice:q('.player_progress:not(.player_voice) .player_progress__inner');
        if(visible(el)){
          const r=el.getBoundingClientRect();
          const opts={view:window,bubbles:true,cancelable:true,clientX:r.left+r.width*value,clientY:r.top+r.height/2,button:0};
          for(const name of ['mousedown','mouseup','click'])el.dispatchEvent(new MouseEvent(name,opts));
          done=true;
        }
      }
      return {Guest:!!link,Signed:signed,Login:login,Detail:visible(detail),Player:visible(play),
        Playing:!!playing,Trial:trial,Blocked:blocked,Mid:mid,Seconds:seconds(clock[0]),Duration:seconds(clock[1]),
        Done:done,Volume:volume};
    })
    """;
}
