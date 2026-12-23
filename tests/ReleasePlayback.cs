using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static partial class ReleaseGates
{
    internal sealed class SwitchableProvider : ITrackProvider
    {
        internal int Requests;
        internal bool Offline, Allow;
        internal TaskCompletionSource<LoadedTrack?>? Gate;
        public Task<LoadedTrack> OpenFile(string? file, CancellationToken token) =>
            Task.FromResult(new LoadedTrack(new SeaGlass(), "test", "test", null));
        public Task<BitmapSource?> Picture(Song song, CancellationToken token) => Task.FromResult<BitmapSource?>(null);
        public async Task<LoadedTrack?> OpenSong(Song song, MusicAccount? account, CancellationToken token)
        {
            Requests++;
            if (Offline) throw new HttpRequestException();
            if (Gate != null) return await Gate.Task;
            if (Allow) return await OpenFile(null, token);
            return null;
        }
    }
    static async Task Playback(Widget w)
    {
        var source = new SwitchableProvider();
        using var p = new Player(fn => w.Dispatcher.BeginInvoke(fn), source);
        p.SetMuted(true);
        p.SetVolume(0);
        var song = new Song("requested", "", "", "314", Cloud:true);
        var other = song with { Title="other", Id="315" };
        await p.PlayList([song,other],0,resume:13);
        Require(p.CurrentCloud == song && source.Requests == 1 && p.Status.State == TransportState.Failed,
            "explicit song denial silently switched selection");
        Require(p.Seconds == 13, "denial lost resume point");
        source.Allow = true;
        await p.Toggle();
        Require(p.Playing && p.Muted && Math.Abs(p.Seconds - 13) < 1, "manual retry lost progress");
        await p.Toggle();
        var wait = source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = p.PlayList([other,song],0,resume:17);
        await p.Toggle();
        source.Gate = null;
        wait.SetResult(null);
        await job;
        Require(!p.Playing && !p.Busy && p.CurrentCloud==other && p.Seconds==17, "cancelled load changed selection or progress");
        Console.WriteLine("OK explicit denial, cancelled load and exact retry position");

        source.Offline = true;
        await p.PlayList([song,other],0,resume:19);
        Require(!p.Playing && p.Seconds==19 && p.CurrentCloud==song,"outage lost playback intent");
        int before = source.Requests;
        source.Offline = false;
        await p.Reconnect();
        await p.Reconnect();
        Require(p.Playing && p.Muted && Math.Abs(p.Seconds - 19)<1 && source.Requests==before+1,
            "reconnect must resume exactly once, from the selected song");
        await p.Toggle();
        await p.Reconnect();
        Require(!p.Playing, "connection event resumed a paused track");
        foreach (var step in new[] { "mode", "expiry", "lock", "superseded", "still offline" })
        {
            source.Offline = true;
            await p.PlayList([song,other],0,resume:9);
            if (step=="mode") { p.WaitFor("locked",""); p.Independent(); }
            if (step=="lock") p.CancelRecovery();
            if (step=="superseded") p.RestoreQueue([other],0,11);
            before = source.Requests;
            source.Offline = step=="still offline";
            await p.Reconnect(Environment.TickCount64 + (step=="expiry"?61000:0));
            await p.Reconnect();
            Require(!p.Playing && source.Requests == before + (step=="still offline"?1:0), "unexpected retry "+step);
        }
        Require(!NetworkRecovery.CanResume(new HttpRequestException("restricted",null,System.Net.HttpStatusCode.Forbidden))
            && !NetworkRecovery.CanResume(new HttpRequestException("rate limited",null,System.Net.HttpStatusCode.TooManyRequests))
            && !NetworkRecovery.CanResume(new InvalidDataException()), "denials are not outages");
        int signIns = 0;
        p.RequestAccess = () => { signIns++; return Task.CompletedTask; };
        p.RestoreQueue([song with { Online = false }],0,18);
        await p.Reconnect();
        Require(p.WaitingForRights && signIns==0,"automatic sign-in on restore");
        await p.Toggle();
        Require(signIns==1 && !p.Playing && p.Deferred?.Seconds==18, "one click must offer authorization for a blocked restored queue");

        var toolbar = new AccountToolbar(MusicServices.Net, false, false);
        var toggle = (System.Windows.Automation.Provider.IToggleProvider)
            new System.Windows.Automation.Peers.CheckBoxAutomationPeer(toolbar.Remember);
        int rememberChanges = 0;
        toolbar.RememberChanged += () => rememberChanges++;
        toggle.Toggle(); toggle.Toggle();
        Require(rememberChanges==2 && toolbar.Remember.IsChecked==false,"remember login choice lost");
        var real = new TrackProvider(MusicSources.Shared.NetEase);
        try
        {
            await real.OpenSong(new Song("missing", "", "", "", Path.GetFullPath(".check/fixture-not-found.wav")), null, default);
            throw new InvalidOperationException("missing file treated as cloud denial");
        }
        catch(FileNotFoundException) { }
        var link = new ConnectionPolicy();
        for (int i=0;i<256;i++)
        {
            int old = link.BeginScan(false)!.Value;
            Require(link.BeginScan(false)==null, "overlapping automatic scan");
            int active = link.BeginScan(true)!.Value;
            link.EndScan(old);
            Require(link.OwnsScan(active) && !link.OwnsScan(old), "late automatic scan stole explicit connection");
            link.Restart();
            Require(!link.OwnsScan(active), "mode change left a stale scan");
        }
        Console.WriteLine("OK 256 overlapping Windows session scans, explicit preference and mode switches");
        Console.WriteLine("OK one-shot reconnect, intervening actions, rights prompting, missing local file, accessible account controls");
    }
}
