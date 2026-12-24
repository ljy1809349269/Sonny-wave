using System.Text.Json;
using System.Text.Json.Serialization;

namespace SonnyWave;

internal enum MotionQuality { Smooth, Economy, Off }
internal enum PlayerLayout { Full, Mini, Disc, HoverVinyl }

internal sealed record ScreenLocation(string Device, double Horizontal, double Vertical);
internal sealed class Settings
{
    public bool Linked { get; set; }
    public MusicApp PreferredPlayer { get; set; } = MusicApp.NetEase;
    public bool AutoConnect { get; set; } = true;
    public bool LockPlayer { get; set; }
    public bool PauseLinkedOnReturn { get; set; }
    public bool ShowAccountInfo { get; set; }
    public bool AutoSync { get; set; }
    public bool FollowSystem { get; set; }
    public bool LockPosition { get; set; }
    public bool SnapEdges { get; set; } = true;
    public ScreenLocation? Screen { get; set; }
    public bool RememberPosition { get; set; } = true;
    public bool TintFromArt { get; set; } = true;
    public bool SaveEnergy { get; set; } = true;
    public bool DiagnosticsEnabled { get; set; }
    public bool Guided { get; set; }
    public double GlassOpacity { get; set; } = 1;
    public MotionQuality Motion { get; set; }
    public PlayerLayout Layout { get; set; }
    public bool Muted { get; set; }
    public bool Cd { get; set; }
    public bool Dark { get; set; }
    public bool Desktop { get; set; } = true;
    public bool Pinned { get; set; }
    public bool Repeat { get; set; }
    public bool Shuffle { get; set; }
    public int CacheThresholdMB { get; set; }
    public bool RememberNetEase { get; set; }
    // Remembering a choice is not evidence of a valid website session.
    // Existing remembered profiles still get their normal first restore.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NetEaseSignInRequired { get; set; }
    internal bool CanRestoreNetEase => RememberNetEase && !NetEaseSignInRequired;
    internal void SetNetEasePreference(bool remember, bool verified)
    {
        RememberNetEase = remember;
        NetEaseSignInRequired = remember && !verified;
    }
    internal void EndNetEaseSession(bool expired) => SetNetEasePreference(expired && RememberNetEase, verified: false);
    public bool RememberQQ { get; set; }
    public int QueueIndex { get; set; }
    public bool QueueCleared { get; set; }
    public double QueueTime { get; set; }
    public Dictionary<string, double> ScrollPositions { get; set; } = [];
    public string? CloudSong { get; set; }
    internal const double DefaultZoom = .8, MinZoom = .54, MaxZoom = 1.55;
    public double Zoom { get; set; } = DefaultZoom;
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Volume { get; set; } = .4;
    public List<string> Files { get; set; } = [];
    public int Index { get; set; }
    public double Time { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; set; }
}
