namespace SonnyWave;

// Shared by the settings window, keyboard and tray. Playback order has a single setter.
internal sealed class SettingsViewModel(Settings settings, Player player)
{
    internal MusicApp Target => settings.PreferredPlayer == MusicApp.QQ ? MusicApp.QQ : MusicApp.NetEase;
    internal MusicApp Connected => MediaSourceInfo.Identify(player.SourceId ?? "");
    internal string ConnectionText => !player.Linked ? "独立播放" : player.Remote == null || player.Disconnected ?
        (settings.AutoConnect ? "等待播放器" : "尚未连接") : "已连接 · " + MediaSourceInfo.Name(Connected);
    internal int Order => player.Repeat ? 2 : player.Shuffle ? 1 : 0;
    internal void SetOrder(int order)
    {
        player.Shuffle = order == 1;
        player.Repeat = order == 2;
    }
    internal void Restore()
    {
        SetOrder(settings.Repeat ? 2 : settings.Shuffle ? 1 : 0);
        player.SetVolume(settings.Volume);
        player.SetMuted(settings.Muted);
        player.Files = settings.Files;
        player.Index = settings.Index;
    }
    internal void Capture(double left, double top, bool cd, bool dark, bool pinned, bool manualOther)
    {
        settings.Left = left; settings.Top = top;
        settings.Cd = cd; settings.Dark = dark; settings.Pinned = pinned;
        settings.Linked = player.Linked && !manualOther;
        settings.Muted = player.Muted;
        settings.Volume = player.Volume;
        settings.Shuffle = player.Shuffle; settings.Repeat = player.Repeat;
        settings.Files = player.Files; settings.Index = player.Index;
        if (player.Deferred is { } waiting)
        {
            settings.CloudSong = waiting.Songs[waiting.Index].Id;
            settings.QueueIndex = waiting.Index;
            settings.QueueTime = waiting.Seconds;
            return;
        }
        if (player.Linked || player.Busy) return;
        settings.CloudSong = player.CurrentCloud?.Cloud == true ? player.CurrentCloud.Id : null;
        settings.QueueIndex = player.Queue?.SourceIndex ?? 0;
        // Failed opens retain the selected track's checkpoint. Never carry
        // over a previous song's time into a newly selected queue.
        settings.QueueTime = player.Queue == null ? 0 : player.Seconds;
        if (player.CloudQueue == null) settings.Time = player.Seconds;
    }
}
