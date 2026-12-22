using static System.Math;

namespace SonnyWave;

internal sealed class Motion
{
    public double Mode, Theme, Angle, Speed, Arm, Lift, Groove, Swap = 1;
    internal double Exchange { get; private set; } = 1;
    internal bool Exiting => Exchange < .49;
    internal static double Smooth(double t) { t = Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    internal double Travel => Exiting ? Smooth((Exchange - .16) / .33) : 1 - Smooth((Exchange - .49) / .47);
    internal double Reveal => 1 - Smooth((Travel - .40) / .60);
    internal void ChangeRecord()
    {
        // Successive skips while the old record is leaving replace the incoming
        // sleeve. They never put the outgoing disc back on the spindle.
        if (Exchange >= 1) Exchange = 0;
    }
    internal void Static(bool cd, bool dark, bool playing, double progress)
    {
        Snap(cd, dark);
        Groove = Clamp(progress, 0, 1);
        Arm = Lift = playing && !cd ? 1 : 0;
        Swap = Exchange = 1;
        Speed = 0;
        Array.Clear(Levels);
    }
    public double[] Levels = new double[21];
    static double Follow(double a, double b, double dt, double tau)
    {
        double v = b + (a - b) * Exp(-dt / tau);
        return Abs(v - b) < .00035 ? b : v;
    }
    double startMode, targetMode, elapsed = .54, velocity, initialVelocity;
    public void Snap(bool cd, bool dark)
    {
        Mode = startMode = targetMode = cd ? 1 : 0; Theme = dark ? 1 : 0; elapsed = .54; initialVelocity = velocity = 0;
    }
    public void Step(double dt, bool cd, bool dark, bool playing, float[]? bands, double progress = 0)
    {
        if (targetMode != (cd ? 1 : 0))
        {
            targetMode = cd ? 1 : 0; startMode = Mode; elapsed = 0; initialVelocity = velocity;
        }
        // Cubic Hermite interpolation preserves velocity when a switch is reversed.
        elapsed += dt;
        double t = Min(1, elapsed / .54);
        Mode = Clamp(startMode + (targetMode - startMode) * t * t * (3 - 2 * t) + .54 * initialVelocity * t * (1 - t) * (1 - t), 0, 1);
        velocity = (targetMode - startMode) * 6 * t * (1 - t) / .54 + initialVelocity * (1 - t) * (1 - 3 * t);
        Theme = Follow(Theme, dark ? 1 : 0, dt, .095);
        // 33 1/3 RPM. Integrate the motor response analytically, including coast-down.
        Exchange = Min(1, Exchange + dt / (.86 - .14 * Mode));
        bool motor = playing && Exchange >= .55;
        double old = Speed, goal = motor ? 200 - 154 * Mode : 0;
        double tau = motor ? .195 : Exchange < 1 ? .105 : .36 - .1 * Mode;
        Speed = goal + (old - goal) * Exp(-dt / tau);
        Angle = (Angle + goal * dt + (old - Speed) * tau) % 360;
        if (!playing && Speed < .16) Speed = 0;
        bool cue = playing && Mode < .98 && Exchange >= .79;
        Arm = Follow(Arm, cue ? 1 : Lift < .18 ? 0 : Arm, dt, cue ? .135 : .17);
        Lift = Follow(Lift, cue && Arm > .93 ? 1 : 0, dt, .065);
        if (!Exiting) Groove = Follow(Groove, Clamp(progress, 0, 1), dt, .13);
        Swap = Min(1, Swap + dt / .43);
        for (int i = 0; i < Levels.Length; i++)
        {
            float level = playing && bands != null ? bands[i] : 0;
            Levels[i] = Follow(Levels[i], level, dt, level > Levels[i] ? .04 : .16);
        }
    }
    internal bool Transitioning => Exchange < 1 || elapsed < .54 || Swap < 1 || Theme is > 0 and < 1;
    public bool Active => Transitioning || Arm > 0 || Lift > 0 || Speed > 0 || Levels.Any(v => v > .001);
}
