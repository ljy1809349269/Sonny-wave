using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using SonnyWave;
using NAudio.Wave;

internal static class QQPlaybackChecks
{
    static void Check(bool ok, string feature)
    {
        if (!ok) throw new InvalidOperationException(feature);
        Console.WriteLine("OK " + feature);
    }
    static async Task Until(Func<bool> condition)
    {
        for (int i=0; i<140 && !condition(); i++) await Task.Delay(50);
        if (!condition()) throw new TimeoutException("state transition timed out");
    }

    internal sealed class Site : IQQSite
    {
        internal bool LoginGranted = true, Trial, Signed, Loading, Paused, Switched, Playing, HoldLogin;
        internal bool Offline;
        internal int Logins, Selections;
        internal string Track = "";
        internal double Time, Level;
        internal TaskCompletionSource<bool>? Hold;
        internal TaskCompletionSource<QQPageState>? PauseAck;
        public bool Muted { get; set; } = true;
        public Task Navigate(string address, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!QQControls.Trusted(address)) throw new InvalidDataException();
            Track = address.Split('/')[^1];
            Loading = true; Time = 0; Playing = false;
            return Task.CompletedTask;
        }
        public Task<QQPageState> Read(string action = "", double value = 0)
        {
            if (Offline) throw new HttpRequestException();
            if (action == "select")
            {
                Loading = false;
                Selections++;
                Playing = Signed && !Trial;
            }
            if (action == "play") Playing = Signed && !Trial;
            if (action == "pause" && PauseAck != null) return PauseAck.Task;
            if (action == "pause") { Playing = false; Paused = true; }
            if (action == "seek") Time = value * 200;
            if (action == "volume") Level = value;
            if (action == "" && Playing && Time < 2) Time++;
            return Task.FromResult(new QQPageState(Guest: !Signed, Signed: Signed, Login: !Loading && !Signed,
                Detail: Loading, Player: !Loading, Playing: Playing, Trial: !Loading && Trial,
                Mid: Switched ? "001OTHER000000" : Track, Duration: 200, Seconds: Time, Done: true, Volume: Level));
        }
        public async Task<bool> Login(CancellationToken ct)
        {
            Logins++;
            if (HoldLogin)
            {
                Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return await Hold.Task;
            }
            return Signed = LoginGranted;
        }
        public Task Logout() { Signed = false; return Task.CompletedTask; }
        public void Reset() { Muted = true; Playing = false; Switched = false; }
        public void Dispose() => Reset();
    }
    const string First = "001AAAA0000001", Second = "002BBBB0000002";
    static readonly Song One = new("第一首", "歌手", "专辑", First);
    static readonly Song Two = new("第二首", "歌手", "专辑", Second);
    internal static async Task Run(Widget w)
    {
        Check(One.QQ && Two.QQ && One.Same(One with { File = "match" }) &&
            !One.Same(One with { Cloud = true }) && !One.Same(Two), "QQ identity survives local matching and differs from NetEase");
        Check(!QQControls.Trusted("https://y.qq.com.example.org/") && !QQControls.Trusted("https://x@y.qq.com/") &&
            !QQControls.Trusted("http://y.qq.com/") && !QQControls.Trusted("https://y.qq.com:8443/"), "QQ playback host boundaries");
        var site = new Site();
        w.ConfigureQQ(site);
        var p = w.P; p.SetVolume(0); p.SetMuted(true);
        var s = w.F.Shelf;
        var lib = s.Library;
        var folder = Path.GetFullPath(Path.Combine(".check", "qq-switch-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "local.wav");
        using(var stream = new SeaGlass()) WaveFileWriter.CreateWaveFile(path, stream);
        var net = new Song("已有网易云歌曲", "测试", "本地匹配", "98765", File: path, Online: false, Cloud: true);
        var localQQ = One with { File = path };
        lib.Local.Add(net);
        lib.Put(new MixList(MusicServices.Net,"55","网易云歌单",1,[net]));
        var qlist = lib.Put(new MixList(MusicServices.QQ,"album:31","QQ 专辑",2,[One,Two]));
        s.Select(); s.Open = true; s.Settle();
        int At(int x, int y) => w.Hit(new Point(x, s.Top + y));
        Check(At(160, 177)==100 && At(491,177)==101 && At(491,225)==103, "playlist title opens, play icon switches with one action");
        await w.LibraryClick(101);
        Check(s.Home && s.Open && p.PlayingQQ && p.Playing && p.Queue?.Index==0 && site.Logins==1 &&
            site.Selections==2 && site.Muted && p.Duration==200 && s.PlayingList==LibraryViewModel.Key(qlist),
            "first QQ selection signs in once and resumes the same track");
        Check(lib.Recent.Single().Same(One), "QQ playback recorded once in transient history");
        await w.LibraryClick(101);
        Check(!p.Playing && site.Paused, "same icon pauses");
        await w.LibraryClick(101);
        await p.Seek(.43);
        Check(p.Playing && Math.Abs(p.Seconds-86)<1, "resume and seek the selected QQ song");
        await p.Skip(1);
        Check(p.CurrentCloud==Two && site.Logins==1 && p.Playing, "next QQ song reuses login");
        await p.Seek(.32);
        await w.LibraryClick(103);
        Check(p.CurrentCloud==net && !p.PlayingQQ && site.Muted && !site.Playing && p.Playing && p.Muted,
            "one action switches from QQ to matched NetEase, no overlapping audio");
        await w.LibraryClick(101);
        Check(p.PlayingQQ && p.CurrentCloud==Two && Math.Abs(p.Seconds-64)<1 && site.Logins==1 && p.Bands==null,
            "one action switches back to QQ and resumes the previous song and position");
        await w.LibraryClick(100);
        Check(s.List==qlist && At(440,146)==101 && At(498,146)==100, "QQ detail has separate row and like targets");
        await w.LibraryClick(101); Check(lib.Liked.Single().Same(One), "like a QQ track without a file");
        await w.LibraryClick(101); Check(lib.Liked.Count==0, "remove QQ favorite");
        await p.PlayList([localQQ],0);
        Check(p.Playing && !p.PlayingQQ && site.Muted && !site.Playing && p.Bands!=null, "local QQ match is preferred without a website request");
        site.Trial=true;
        await p.PlayList([One,Two],0);
        Check(p.Status.State==TransportState.Failed && !p.Playing && site.Muted && p.CurrentCloud==One,
            "preview cannot be reported as a full track or silently substituted");
        site.Signed=false; site.Trial=false; site.LoginGranted=false;
        await p.PlayList([Two],0);
        Check(!p.Playing && !p.Busy && p.CurrentCloud==Two && site.Muted, "cancel login retains paused selection");
        site.HoldLogin=true;
        var outstanding = p.PlayList([One,Two],0);
        await Until(()=>site.Hold!=null);
        await p.PlayList([net],0);
        site.Hold!.SetResult(true);
        await outstanding;
        Check(p.Playing && p.CurrentCloud==net && site.Muted && !site.Playing, "late sign-in cannot replace a newer playlist");
        site.Signed=true; site.HoldLogin=false;
        var older = p.PlayList([One],0);
        await Task.Delay(120);
        var latest = p.PlayList([Two],0);
        await Task.WhenAll(older, latest);
        Check(p.Playing && p.PlayingQQ && p.CurrentCloud==Two && site.Track==Second, "rapid changes select only the latest song");
        p.SetVolume(.32);
        Check(site.Muted && Math.Abs(site.Level-.32)<.01, "independent volume follows player and respects mute");
        p.Enqueue(lib, net, true);
        await p.Seek(.998);
        site.Switched=true;
        await Until(()=>p.CurrentCloud==net && p.Playing);
        Check(site.Muted && !p.PlayingQQ && !site.Playing, "natural QQ finish returns to local queue without overlapping client sound");
        p.RestoreQueue([One,Two,net],1,76);
        Check(!p.Playing && p.CurrentCloud==Two && p.Seconds==76, "restoring a QQ selection does not play or request login");
        await p.Toggle();
        Check(p.Playing && p.PlayingQQ && Math.Abs(p.Seconds-76)<1, "resume saved QQ position");
        p.WaitFor("等待","模拟");
        Check(p.Linked && !site.Playing && site.Muted, "media link mode releases QQ");
        p.Independent();
        Check(!p.Playing && p.CurrentCloud==Two && Math.Abs(p.Seconds-76)<1, "mode handoff keeps queue and time");
        await p.Toggle();
        await p.Seek(.997);
        await p.Toggle();
        await Task.Delay(1200);
        Check(!p.Playing && p.PlayingQQ && p.Seconds>198, "pausing near the end keeps the QQ track loaded");
        await p.Seek(.4);
        await p.Toggle();
        int previousLogins = site.Logins;
        site.Offline=true;
        await Until(()=>p.Status.State == TransportState.Failed);
        Check(site.Muted && p.CurrentCloud==Two && Math.Abs(p.Seconds-80)<2, "QQ disconnect retains the last track position");
        site.Offline=false;
        await p.Reconnect();
        Check(p.PlayingQQ && p.Playing && Math.Abs(p.Seconds-80)<3 && site.Logins==previousLogins, "QQ reconnect resumes without a login prompt");
        p.PauseForQQLogout();
        Check(!p.Playing && !site.Playing && site.Muted && p.CurrentCloud==Two, "sign out stops only QQ and keeps queue");
        await p.Toggle();
        site.Offline = true;
        await Until(()=>p.Status.State == TransportState.Failed);
        p.PauseForQQLogout();
        site.Offline = false;
        int previousSelections = site.Selections;
        await p.Reconnect();
        Check(!p.Playing && site.Selections==previousSelections, "logout during an outage cancels the pending retry");
        Check(!w.IsVisible && new WindowInteropHelper(w).Handle==IntPtr.Zero && w.DesktopHandle==IntPtr.Zero,
            "no desktop host or user input");
        p.ClearQueue();
    }
}
