namespace SonnyWave;

// SMTC can deliver play/pause before the next position update. In particular,
// QQ Music reuses the pause timestamp for its first few playing samples.
internal sealed class MediaTimeline
{
    DateTimeOffset reported, anchor;
    double raw, position;
    bool seen;
    internal bool Playing { get; private set; }
    internal double Duration { get; private set; }
    internal double At(DateTimeOffset now) =>
        Math.Clamp(position + (Playing ? Math.Max(0, (now - anchor).TotalSeconds) : 0), 0, Duration);

    internal void Update(bool playing, double seconds, double duration, DateTimeOffset timestamp, DateTimeOffset now)
    {
        Duration = double.IsFinite(duration) ? Math.Max(0, duration) : 0;
        seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, Duration) : 0;
        bool same = seen && timestamp == reported && seconds == raw;
        if (same && Playing == playing) return;
        bool resumed = seen && !Playing && playing;
        // Unchanged samples keep the extrapolated point at the transition.
        // A deliberately changed position (seek) always takes precedence.
        position = same ? At(now) : seconds;
        var age = (now - timestamp).TotalSeconds;
        anchor = same || !playing || timestamp.Year < 2000 || age < 0 ||
            age > Math.Max(Duration, 60) || resumed && age > 1 ? now : timestamp;
        reported = timestamp;
        raw = seconds;
        Playing = playing;
        seen = true;
    }
    internal void Clear()
    {
        seen = Playing = false;
        raw = position = Duration = 0;
        reported = anchor = default;
    }
}
