using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace SonnyWave;

internal sealed partial class Widget
{
    readonly ConnectionPolicy connection = new();
    bool restoringLink;
    long nextScan;
    internal MusicApp Target => options.Target;
    internal MusicApp Connected => options.Connected;
    internal string LinkStatus => options.ConnectionText;
    internal string ConnectionHint
    {
        get
        {
            if (P.Linked && P.Remote != null && !P.Disconnected)
                return P.Duration > 0 ? "进度由客户端提供，音量只影响已连接的应用。" : "客户端暂未提供歌曲进度，播放后会自动重试。";
            return Target == MusicApp.NetEase
                ? "在网易云的「设置 → 系统」勾选「开启 SMTC」，再播放歌曲。"
                : "先在 QQ 音乐中播放歌曲，等待 Windows 识别播放器。";
        }
    }
    internal Action? LinkUI;
    void Standby()
    {
        string title = S.LockPlayer ? MediaSourceInfo.Name(Target) : "播放器联动";
        P.WaitFor(title, S.AutoConnect ? "等待音乐播放" : "请在设置中连接");
        ResetMixer();
        LinkUI?.Invoke();
    }
    internal void SelectMode(bool linked, bool startup = false)
    {
        connection.Restart(); ++importRevision;
        if (!linked)
        {
            P.Independent();
            P.ReconcileQueue();
            ResetMixer();
            LinkUI?.Invoke();
        }
        else
        {
            if (!P.Linked && !startup) Save();
            Standby();
            if (S.AutoConnect) _ = Scan();
        }
        if (!startup) Save();
    }
    internal void ConnectTo(MusicApp app)
    {
        if (!P.Linked) Save();
        S.PreferredPlayer = app;
        connection.Restart(); ++importRevision;
        Standby(); Save();
        _ = Scan(true);
    }
    void Attach(Session session, bool manual = false)
    {
        if (manual)
        {
            ++importRevision;
            if (!P.Linked) Save();
            MusicApp app;
            try { app = MediaSourceInfo.Identify(session.SourceAppUserModelId); } catch { Hint("播放器已断开"); return; }
            connection.Restart(app == MusicApp.Other);
            if (!connection.ManualOther) S.PreferredPlayer = app;
        }
        P.Link(session); ResetMixer();
        if (!test) events.Record(AppEvent.LinkConnected);
        if (manual) Save();
        LinkUI?.Invoke();
        _ = UpdateMixer();
    }
    internal void ConfigureLink(bool auto, bool locked)
    {
        connection.Restart();
        S.AutoConnect = auto;
        S.LockPlayer = locked;
        if (locked && Connected != MusicApp.Other) S.PreferredPlayer = Connected;
        if (P.Linked)
        {
            if (P.Remote == null || (locked && Connected != Target)) Standby();
            if (auto) _ = Scan();
        }
        Save();
        LinkUI?.Invoke();
    }
    internal async Task Scan(bool explicitRequest = false)
    {
        if (!P.Linked || closed || connection.BeginScan(explicitRequest) is not int ticket) return;
        nextScan = Environment.TickCount64 + 1700;
        try
        {
            var all = await P.Sessions();
            if (closed || !connection.OwnsScan(ticket) || !P.Linked) return;
            var items = new List<(MediaSourceInfo Source, Session Handle)>();
            foreach (var entry in all)
            {
                try
                {
                    string id = entry.SourceAppUserModelId;
                    var app = MediaSourceInfo.Identify(id);
                    if (app == MusicApp.Other && !(connection.ManualOther && id == P.SourceId)) continue;
                    var status = entry.GetPlaybackInfo().PlaybackStatus;
                    if (status != Status.Closed) items.Add((new(id, app, status == Status.Playing), entry));
                }
                catch { }
            }
            ApplySessions(items, explicitRequest);
        }
        finally { connection.EndScan(ticket); }
    }
    internal void ApplySessions(List<(MediaSourceInfo Source, Session Handle)> items, bool explicitRequest = false)
    {
        if (closed || !P.Linked) return;
        var decision = connection.Evaluate(items.Select(x => x.Source), Target, S.AutoConnect, S.LockPlayer,
            P.SourceId, P.Disconnected, explicitRequest);
        if (decision.Action == LinkAction.Attach)
            Attach(items.First(x => x.Source == decision.Choice).Handle);
        else if (decision.Action == LinkAction.Wait)
        {
            if (P.SourceId != null) events.Record(AppEvent.LinkLost);
            Standby();
            if (explicitRequest) Hint(Target == MusicApp.NetEase ?
                "网易云设置 → 系统 → 开启 SMTC 后播放歌曲" : "请先在 QQ 音乐中播放歌曲", 5);
        }
        LinkUI?.Invoke();
    }
    void MonitorMedia()
    {
        if (!P.Linked || closed) return;
        if (P.Remote != null) _ = P.Refresh();
        if (Environment.TickCount64 >= nextScan && (P.Remote != null || S.AutoConnect))
        {
            _ = Scan();
            if (P.Remote != null) _ = UpdateMixer();
        }
    }
}
