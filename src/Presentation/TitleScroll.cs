namespace SonnyWave;

// Store the location within the current pass. Recomputing the pass from
// playback time and a changing clip width skips whole words on long tracks.
internal sealed class TitleScroll
{
    const double Pause = 1.35;
    double phase, hold = Pause / 2;
    bool reverse;

    internal void Reset()
    {
        phase = 0;
        hold = Pause / 2;
        reverse = false;
    }

    internal void Step(double dt, double span)
    {
        if (span <= 0) { Reset(); return; }
        double travel = Max(1.45, span / 34);
        if (dt <= hold) { hold -= dt; return; }
        dt -= hold;
        hold = 0;
        double duration = travel * (reverse ? phase : 1 - phase);
        if (dt < duration)
        {
            phase = Clamp(phase + (reverse ? -dt : dt) / travel, 0, 1);
            return;
        }
        phase = reverse ? 0 : 1;
        reverse = !reverse;
        hold = Max(0, Pause - (dt - duration));
    }

    internal double Offset(double span) => Motion.Smooth(phase) * span;
}
