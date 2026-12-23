using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using NAudio.Wave;
using SonnyWave;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using State = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal static class MediaButtonChecks
{
    static void Check(bool ok,string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("OK " + name);
    }

    static async Task Until(Func<bool> ready,string name)
    {
        for (int i=0; i<100 && !ready(); ++i) await Task.Delay(40);
        Check(ready(), name);
    }

    static nint Code(int button,int source=0) => (nint)((button|source) << 16);

    // No system key injection, focus changes or global shortcuts. This is the
    // normal regression suite. Its adapter has no HWND and cannot register.
    internal static async Task Local(Widget w)
    {
        var p=w.P;
        p.SetMuted(true);
        p.SetVolume(0);
        int canceled=0;
        using var buttons=new MediaButtons(0,w.Dispatcher,p,()=>canceled++,()=>throw new Exception("adapter failure"));
        p.Changed+=buttons.Refresh;
        try
        {
            buttons.Refresh();
            Check(!buttons.Active && !buttons.AppCommand(Code(14)), "unplayed queue leaves headset keys alone");
            await p.Open(0,false);
            Check(!buttons.Active, "restoring a paused track never claims the system session");
            await p.Toggle();
            await Until(()=>p.Playing && p.Seconds>0,"muted output advances");
            Check(buttons.Active && !buttons.Published && !buttons.AppCommand(Code(10)) && !buttons.AppCommand(Code(11)),
                "unrelated volume and unavailable next ignored");
            var before=p.CommandVersion;
            Check(buttons.AppCommand(Code(47,0x1000)) && buttons.AppCommand(Code(47)) &&
                !p.Playing && p.CommandVersion==before+1,"duplicate explicit pause never restarts the song");
            var position=p.Seconds;
            await Task.Delay(200);
            Check(Math.Abs(p.Seconds-position)<.02,"decoder clock stays paused");
            Check(buttons.AppCommand(Code(46)) && buttons.AppCommand(Code(46)) &&
                p.Playing && p.CommandVersion==before+2,"repeated Play stays playing");
            Check(buttons.AppCommand(Code(14)) && !p.Playing && buttons.AppCommand(Code(14)) && p.Playing,
                "headset toggle pauses and resumes without focus");
            Check(buttons.AppCommand(Code(13)) && !p.Playing && canceled==5,"Stop stays paused, pending starts canceled only on action");
            await p.Toggle();
            p.WaitFor("fixture","waiting");
            Check(!buttons.Active && !buttons.AppCommand(Code(14)) && !buttons.AppCommand(Code(47)),
                "linked mode cannot relay commands back to itself");
            p.Independent();
            Check(!buttons.Active && !p.Playing, "returning to the widget keeps the previous song paused");
            await p.Toggle();
            Check(buttons.Active && p.Playing, "fresh independent playback re-arms the controls");
            p.ClearQueue();
            Check(!buttons.Active && !buttons.AppCommand(Code(46)), "clearing the queue releases ownership");
            var site=new QQPlaybackChecks.Site { Signed=true };
            w.ConfigureQQ(site);
            var one=new Song("Track One","Fixture","Example","001AAAA0000001");
            var two=new Song("Track Two","Fixture","Example","002BBBB0000002");
            await p.PlayList([one,two],0);
            Check(p.PlayingQQ && buttons.Active && buttons.AppCommand(Code(47)), "QQ independent playback accepts Pause");
            await Until(()=>!p.Playing && !site.Playing,"QQ transport paused");
            Check(buttons.AppCommand(Code(46)), "QQ independent playback accepts Play");
            await Until(()=>p.Playing && site.Playing,"QQ transport resumed");
            var ack=site.PauseAck=new(TaskCreationOptions.RunContinuationsAsynchronously);
            before=p.CommandVersion;
            Check(buttons.AppCommand(Code(14)) && buttons.AppCommand(Code(14)) && p.CommandVersion==before+1,
                "rapid combined headset commands wait for the previous browser reply");
            site.PauseAck=null;
            ack.SetResult(await site.Read("pause"));
            await Until(()=>p.CommandVersion==before+2 && p.Playing && site.Playing,"two rapid toggles resume with a delayed browser reply");
            var old=site.PauseAck=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Check(buttons.AppCommand(Code(47)) && buttons.AppCommand(Code(14)),"queue while web pause is pending");
            Check(buttons.AppCommand(Code(11)), "next in a multi-track queue");
            await Until(()=>p.Playing && p.QueuePosition==1,"QQ next track");
            site.PauseAck=null;
            before=p.CommandVersion;
            old.SetResult(await site.Read());
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Check(p.CommandVersion==before && p.Playing && p.QueuePosition==1, "stale pause and queued toggle cannot disturb a new selection");
            Check(buttons.AppCommand(Code(12)), "previous in a multi-track queue");
            await Until(()=>p.Playing && p.QueuePosition==0,"QQ previous track");
            Check(site.Logins==0 && p.Muted && !w.IsVisible && w.DesktopHandle==0,"no sign-in or visible test surface");
            buttons.Dispose();
            Check(!buttons.Active && !buttons.AppCommand(Code(14)), "disposed handler ignores late controls");
        }
        finally { p.Changed-=buttons.Refresh; }
        var source=new ReleaseGates.SwitchableProvider { Allow=true };
        using var cloud=new Player(fn=>w.Dispatcher.BeginInvoke(fn),source);
        cloud.SetVolume(0); cloud.SetMuted(true);
        using var keys=new MediaButtons(0,w.Dispatcher,cloud,()=>{},()=>throw new Exception("adapter failure"));
        cloud.Changed=keys.Refresh;
        var track=new Song("Cloud","Test","","345",Cloud:true);
        await cloud.PlayList([track,track with { Id="346" }],0);
        Check(cloud.Playing && keys.AppCommand(Code(47)) && !cloud.Playing && keys.AppCommand(Code(46)) &&
            cloud.Playing && source.Requests==1, "NetEase fixture resumes without re-fetching the stream");
        source.Gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow=cloud.Skip(1);
        Check(cloud.Busy && keys.AppCommand(Code(47)) && !cloud.Busy, "pause cancels an in-flight next track");
        source.Gate.SetResult(new LoadedTrack(new SeaGlass(),"late","test",null));
        await slow;
        Check(!cloud.Playing && !keys.Active,"late cloud response cannot restart music after a pause");
    }

    // Explicit integration check: Windows receives a temporary SMTC session
    // from the hidden widget. Only address the session with our random title.
    internal static async Task WindowsSession(Widget w)
    {
        var p=w.P;
        p.SetMuted(true);
        p.SetVolume(0);
        w.S.AutoConnect=false;
        string token="SonnyProbe"+Guid.NewGuid().ToString("N");
        string root=Path.GetFullPath(Path.Combine(".check","media-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        string Silent(string name)
        {
            string f=Path.Combine(root,name+".wav");
            using var wav=new WaveFileWriter(f,new WaveFormat(16000,16,1));
            wav.Write(new byte[960000],0,960000);
            return f;
        }
        p.Files=[Silent(token+"A"),Silent(token+"B")];
        var manager=await Manager.RequestAsync();
        async Task<Session?> Own(string name)
        {
            foreach (var item in manager.GetSessions())
            {
                try
                {
                    var metadata=await item.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                    if (metadata?.Title==name) return item;
                }
                catch { /* A different app may have closed. */ }
            }
            return null;
        }
        async Task<Session> Find(string name)
        {
            for(int i=0;i<80;i++)
            {
                if(await Own(name) is { } target) return target;
                await Task.Delay(70);
            }
            throw new TimeoutException("No matching Windows session for the isolated track");
        }
        await p.Open(0,true);
        await Task.Delay(420);
        Check(p.Playing && await Own(token+"A")==null, "baseline: audio output alone cannot receive Windows media keys");
        await p.Toggle();
        var keys=w.EnableMediaButtons();
        try
        {
            Check(!keys.Published && !w.IsVisible,"idle hidden WPF owner does not publish");
            await p.Toggle();
            await Until(()=>p.Playing && p.Seconds>.1,"real silent local track started");
            Check(keys.Published && p.Title==token+"A","Windows transport attached to hidden top-level window");
            var target=await Find(token+"A");
            Check(MediaButtons.IsThisPlayer(target.SourceAppUserModelId) && !MediaButtons.IsThisPlayer("cloudmusic.exe") &&
                !MediaButtons.IsThisPlayer("QQMusic.exe"), "exclude the widget from its own media-link menu");
            w.Conceal();
            await Until(()=>target.GetPlaybackInfo().PlaybackStatus==State.Playing, "Windows reports Playing");
            var options=target.GetPlaybackInfo().Controls;
            Console.WriteLine($"Windows buttons while playing: Play={options.IsPlayEnabled} Pause={options.IsPauseEnabled} Toggle={options.IsPlayPauseToggleEnabled} Next={options.IsNextEnabled} Previous={options.IsPreviousEnabled}");
            Check(options.IsPauseEnabled && options.IsNextEnabled && options.IsPreviousEnabled,
                "Windows advertises pause and queue commands while playing");
            Check(await target.TryPauseAsync(),"Windows accepted explicit Pause");
            await Until(()=>!p.Playing && target.GetPlaybackInfo().PlaybackStatus==State.Paused,"Windows and widget paused");
            Check(target.GetPlaybackInfo().Controls.IsPlayEnabled,"Windows advertises play while paused");
            double saved=p.Seconds;
            await Task.Delay(300);
            Check(Math.Abs(p.Seconds-saved)<.02,"system Pause stops actual clock");
            Check(await target.TryPlayAsync(),"Windows accepted explicit Play");
            await Until(()=>p.Playing && p.Seconds>saved+.1 && target.GetPlaybackInfo().PlaybackStatus==State.Playing,
                "system Play continues from saved position");
            Check(await target.TryTogglePlayPauseAsync(),"Windows accepted headset toggle");
            await Until(()=>!p.Playing && target.GetPlaybackInfo().PlaybackStatus==State.Paused,"headset toggle paused");
            Check(await target.TryTogglePlayPauseAsync(),"Windows accepted second headset toggle");
            await Until(()=>p.Playing,"headset toggle resumed");
            Check(await target.TrySkipNextAsync(),"Windows accepted next");
            await Until(()=>p.Playing && p.Index==1,"actual next local track started");
            target=await Find(token+"B");
            Check(await target.TrySkipPreviousAsync(),"Windows accepted previous");
            await Until(()=>p.Playing && p.Index==0,"actual previous local track started");
            target=await Find(token+"A");
            p.WaitFor("fixture","waiting");
            Check(!keys.Active && !keys.Published && p.Linked, "handoff closes independent session");
            for(int i=0;i<50 && await Own(token+"A")!=null;i++) await Task.Delay(60);
            Check(await Own(token+"A")==null, "old system media entry removed");
            p.Independent();
            await p.Toggle();
            target=await Find(token+"A");
            Check(await target.TryPauseAsync(), "reconnected session responds");
            await Until(()=>!p.Playing,"reconnected session paused");
            var web=new WebAudioChecks.Site();
            w.ConfigureQQ(web);
            await web.Initialize();
            await p.PlayList([new Song(token+"Q","Fixture","PCM","001AAAA0000001")],0);
            Check(p.PlayingQQ && p.Playing && (await web.Read()).Playing,"real WebView2 silent media playing through the QQ transport");
            target=await Find(token+"Q");
            Check(await target.TryTogglePlayPauseAsync(),"system toggle delivered for web playback");
            await Until(()=>!p.Playing && target.GetPlaybackInfo().PlaybackStatus==State.Paused,"web playback reports paused");
            Check(!(await web.Read()).Playing,"actual web media element paused");
            Check(await target.TryPlayAsync(),"system resume delivered for web playback");
            await Until(()=>p.Playing,"web playback resumed");
            Check((await web.Read()).Playing,"actual web media element resumed");
            Check(await target.TryPauseAsync(),"last pause delivered for web playback");
            await Until(()=>!p.Playing,"last web pause applied");
            Check(!w.IsVisible && w.DesktopHandle==0 && p.Muted, "test never displayed a widget and output stayed muted");
        }
        finally { keys.Dispose(); }
        for(int i=0;i<50 && await Own(token+"Q")!=null;i++) await Task.Delay(60);
        Check(await Own(token+"Q")==null,"closed widget releases Windows transport");
    }
}
