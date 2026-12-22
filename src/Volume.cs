using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SonnyWave;

internal readonly record struct Level(double Value, bool Muted);

// A player can own several inactive sessions (including old devices). Remember
// only a previously *active* instance on this connection, never a volume or PID.
internal sealed class MixerBinding
{
    string? activeInstance;
    string? observed;
    internal int Select(IReadOnlyList<(string Id, bool Active)> sessions, bool writing)
    {
        int live = -1, last = -1;
        for (int i = 0; i < sessions.Count; i++)
        {
            var (id, active) = sessions[i];
            if (string.IsNullOrEmpty(id)) return Reject();
            if (active)
            {
                if (live >= 0) return Reject();
                live = i;
            }
            if (id == activeInstance)
            {
                if (last >= 0) return Reject();
                last = i;
            }
        }
        int picked = live >= 0 ? live : last >= 0 ? last : sessions.Count == 1 ? 0 : -1;
        if (picked < 0) return Reject();
        string next = sessions[picked].Id;
        // A device change between the slider event and the background write
        // must not redirect the user's change to a different session.
        if (writing && observed != next) return Reject();
        observed = next;
        activeInstance = live >= 0 || last >= 0 ? next : null;
        return picked;
    }

    int Reject() { activeInstance = observed = null; return -1; }
}

// Only an unambiguous app audio session may be changed. No endpoint-volume fallback.
internal static class AppMixer
{
    internal static MusicApp Owner(string process) => process.ToLowerInvariant() switch
    {
        "cloudmusic" => MusicApp.NetEase,
        "qqmusic" or "qqmusicplayer" => MusicApp.QQ,
        _ => MusicApp.Other
    };
    internal static Level? ReadOrSet(MusicApp app, Level? desired, System.Threading.CancellationToken token, MixerBinding binding)
    {
        if (app == MusicApp.Other || token.IsCancellationRequested) return null;
        return SessionLevel(pid =>
        {
            using var process = Process.GetProcessById(pid);
            return Owner(process.ProcessName) == app;
        }, desired, token, binding);
    }
    internal static Level? SessionLevel(Func<int, bool> matchesPlayer, Level? desired, System.Threading.CancellationToken token, MixerBinding? binding = null)
    {
        var matches = new List<AudioSessionControl>();
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (device)
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var audio = sessions[i];
                        try
                        {
                            if (!audio.IsSystemSoundsSession && audio.GetProcessID > 0 && audio.State != AudioSessionState.AudioSessionStateExpired)
                            {
                                if (matchesPlayer((int)audio.GetProcessID)) { matches.Add(audio); continue; }
                            }
                        }
                        catch { }
                        audio.Dispose();
                    }
                }
            var keys = matches.Select(x => (x.GetSessionInstanceIdentifier, x.State == AudioSessionState.AudioSessionStateActive)).ToArray();
            int selected = (binding ?? new MixerBinding()).Select(keys, binding != null && desired.HasValue);
            if (selected < 0 || token.IsCancellationRequested) return null;
            var level = matches[selected].SimpleAudioVolume;
            if (desired is Level target)
            {
                level.Volume = (float)Clamp(target.Value, 0, 1);
                if (level.Mute != target.Muted) level.Mute = target.Muted;
            }
            return new(level.Volume, level.Mute);
        }
        catch { return null; }
        finally { foreach (var audio in matches) audio.Dispose(); }
    }
}

internal sealed partial class Widget
{
    Level? appLevel, pendingLevel;
    bool mixerBusy;
    MixerBinding mixerBinding = new();
    System.Threading.CancellationTokenSource mixerLife = new();
    internal Level? CurrentLevel => P.Linked ? (P.Remote != null && !P.Disconnected ? appLevel : null) : new(P.Volume, P.Muted);
    internal void ResetMixer()
    {
        mixerLife.Cancel(); mixerLife.Dispose(); mixerLife = new();
        appLevel = pendingLevel = null;
        mixerBinding = new();
        F.VolumeLife = 0;
        LevelChanged();
    }
    internal void LevelChanged()
    {
        F.VolumeLevel = CurrentLevel;
        LinkUI?.Invoke();
        Wake();
    }
    internal async Task UpdateMixer()
    {
        if (mixerBusy || closed || !P.Linked || P.Disconnected || Connected == MusicApp.Other) return;
        mixerBusy = true;
        try
        {
            do
            {
                var token = mixerLife.Token;
                var app = Connected;
                var desired = pendingLevel; pendingLevel = null;
                var binding = mixerBinding;
                var actual = await Task.Run(() => AppMixer.ReadOrSet(app, desired, token, binding));
                if (closed || !P.Linked) return;
                if (token.IsCancellationRequested || app != Connected) continue;
                if (pendingLevel == null)
                {
                    appLevel = actual; LevelChanged();
                    if (desired != null && actual == null) Hint("无法调节该应用，请使用原播放器");
                }
                if (pendingLevel != null) await Task.Delay(32);
            } while (!closed && P.Linked && pendingLevel != null);
        }
        finally { mixerBusy = false; }
    }
    internal void ChangeLevel(double? amount = null, bool mute = false, bool show = true)
    {
        if (CurrentLevel is not Level current)
        {
            Hint(P.Remote == null ? "尚未连接播放器" : "请使用原播放器调节音量");
            _ = UpdateMixer(); return;
        }
        double value = Clamp(amount ?? current.Value, 0, 1);
        var next = new Level(value, mute ? !current.Muted : amount == null && current.Muted);
        if (!P.Linked)
        {
            P.SetVolume(value); P.SetMuted(next.Muted);
            SaveAfterGesture();
        }
        else
        {
            appLevel = pendingLevel = next; _ = UpdateMixer();
        }
        if (show) F.VolumeLife = 2.8;
        LevelChanged();
    }
}

internal sealed partial class Face
{
    internal Level? VolumeLevel;
    internal double VolumeLife;
    internal Point Speaker => VinylMode ? new(40, 166) : new(LibraryButton.X, 116);
    internal double GainStart => VinylMode ? 25 : 285 + 5 * M;
    internal double GainEnd => VinylMode ? 261 : Speaker.X - 78;
    static readonly Geometry SpeakerShape = Geometry.Parse("M-11,-4 L-6,-4 L0,-9 L0,9 L-6,4 L-11,4 Z");
    static readonly Geometry LowArc = Geometry.Parse("M3,-4 Q7,0 3,4");
    static readonly Geometry HighArc = Geometry.Parse("M6,-7 Q14,0 6,7");
    internal void DrawVolume(DrawingContext dc, Brush ink, Brush secondary)
    {
        var p = Speaker;
        var level = VolumeLevel;
        var open = VolumeLife > 0 && level.HasValue;
        var accent = Mix(0xd85518, 0xffaa68);
        if (!VinylMode && !open) Text(dc, Player.Artist, 285 + 6 * M, 98 + M, 23, secondary, (int)(p.X - 308 - 6 * M));
        else if (!VinylMode)
        {
            double v = level!.Value.Value;
            var track = new Rect(GainStart, p.Y - 2.5, GainEnd - GainStart, 5);
            dc.DrawRoundedRectangle(Mix(0x7a96aa, 0xe4f1ff, 90), null, track, 3, 3);
            var fill = level.Value.Muted ? secondary : accent;
            track.Width *= v;
            dc.DrawRoundedRectangle(fill, null, track, 3, 3);
            dc.DrawEllipse(fill, null, new Point(track.Right, p.Y), 6, 6);
            Text(dc, $"{v:P0}", GainEnd + 10, p.Y - 11, 15, ink, 49, true);
        }
        var color = level == null ? Mix(0x4a6980, 0xc6dced, 145) : Hover == UiKey.Speaker || open ? accent : secondary;
        if (Heat[UiKey.Speaker] > 0 || open) dc.DrawEllipse(B(0xffffff, open ? 67 : (int)(67 * Heat[UiKey.Speaker])), null, p, 15, 15);
        dc.PushTransform(new TranslateTransform(p.X, p.Y));
        if (Down==UiKey.Speaker) dc.PushTransform(new ScaleTransform(.88,.88));
        dc.DrawGeometry(color, null, SpeakerShape);
        var pen = new Pen(color, 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (level is { Muted: true } or { Value: <= 0 })
        {
            dc.DrawLine(pen, new Point(4, -3), new Point(10, 3)); dc.DrawLine(pen, new Point(4, 3), new Point(10, -3));
        }
        else
        {
            dc.DrawGeometry(null, pen, LowArc);
            if (level is not { Value: < .45 }) dc.DrawGeometry(null, pen, HighArc);
        }
        if (Down==UiKey.Speaker) dc.Pop();
        dc.Pop();
    }
}
