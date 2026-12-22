namespace SonnyWave;

// The local coordinate system is the same one used by the renderer. During
// the hover reveal each target travels with its own animated control.
internal sealed partial class Face
{
    static readonly int[] fullTargets = [UiKey.Speaker, UiKey.Gain, UiKey.Library, UiKey.Previous, UiKey.Play, UiKey.Next, UiKey.Seek];
    static readonly int[] miniTargets = [UiKey.Previous, UiKey.Play, UiKey.Next, UiKey.Seek];
    static readonly int[] discTargets = [UiKey.Previous, UiKey.Play, UiKey.Next];
    static readonly int[] cardTargets = [UiKey.Queue, UiKey.Speaker, UiKey.Gain, UiKey.Library, UiKey.Previous, UiKey.Play, UiKey.Next, UiKey.Seek];

    internal ReadOnlySpan<int> PlayerActions => Layout switch
    {
        PlayerLayout.Mini => miniTargets,
        PlayerLayout.Disc => Controls > .14 ? discTargets : [],
        PlayerLayout.HoverVinyl => cardTargets,
        _ => fullTargets
    };

    internal HitRegion Target(int key)
    {
        bool mini = Layout == PlayerLayout.Mini;
        HitRegion Track(double start, double end, double y, double pad, double half) =>
            new(key, new Rect(start - pad, y - half, end - start + 2 * pad, 2 * half));
        if (key == UiKey.Seek && Layout == PlayerLayout.Full)
        {
            double top = ProgressY - 13;
            double bottom = Max(ProgressY + 13, SeekLineY + 4.5);
            return Track(ProgressStart, ProgressEnd, (top + bottom) / 2, 6, (bottom - top) / 2);
        }
        return key switch
        {
            UiKey.Disc => HitRegion.Disc(key, new(X, Y), R),
            UiKey.Library => HitRegion.Disc(key, LibraryButton, VinylMode ? 25 : 18),
            UiKey.Speaker => HitRegion.Disc(key, Speaker, VinylMode ? 23 : 15),
            UiKey.Gain => Track(GainStart, GainEnd, VinylMode ? CardVolumeY : Speaker.Y, VinylMode ? 9 : 8, VinylMode ? 14 : 13),
            UiKey.Seek => Track(ProgressStart, ProgressEnd, ProgressY, VinylMode ? 7 : mini ? 3 : 5, VinylMode ? 15 : mini ? 8 : 13),
            UiKey.Queue => new(key, QueueBadge, QueueBadge.Height / 2),
            UiKey.Previous or UiKey.Play or UiKey.Next => HitRegion.Disc(key, new(ButtonX(key), ButtonY),
                VinylMode ? 29 : mini ? 22 : Layout == PlayerLayout.Disc ? 23 : 24 + 7 * M),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
    }

    internal int HitPlayer(Point point)
    {
        foreach (int key in PlayerActions)
        {
            if (key == UiKey.Gain && (VolumeLife <= 0 || VolumeLevel == null)) continue;
            var local = point;
            if (VinylMode)
            {
                var part = Part(key);
                if (!part.Ready) continue;
                local = part.Map(point);
            }
            if (Target(key).Contains(local)) return key;
        }
        return VinylMode ? UiKey.Surface : UiKey.Outside;
    }
}
