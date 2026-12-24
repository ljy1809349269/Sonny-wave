using System.Diagnostics;
using System.Windows.Threading;

namespace SonnyWave;

// WPF can raise Rendering more than once for one composition timestamp.
// Follow distinct frames during direct manipulation and short smooth transitions.
// At rest keep the 60/30 Hz budget, retaining fractional periods on fast screens.
internal sealed class FramePacer
{
    TimeSpan? previous;
    double due;
    internal void Reset() { previous = null; due = 0; }
    internal bool Take(TimeSpan time, MotionQuality quality, bool transition, bool direct)
    {
        if (previous == time) return false;
        double now = time.TotalSeconds;
        bool first = previous == null || time < previous;
        previous = time;
        double step = quality == MotionQuality.Economy ? 1d/30 : 1d/60;
        if (first || direct || transition && quality != MotionQuality.Economy || now - due >= step)
            due = now + step;
        else
        {
            if (now + .001 < due) return false;
            due += step;
        }
        return true;
    }
}

internal sealed class FrameScheduler : IDisposable
{
    readonly Func<double, bool> render;
    readonly DispatcherTimer clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    readonly FramePacer pacer = new();
    long last;
    TimeSpan? previous;
    MotionQuality quality;
    bool transition, direct, subscribed, immediate;
    internal bool FollowingDisplay => subscribed;
    // A short highlight may follow the display in smooth mode. It never
    // enables the display clock on its own or overrides the economy cap.
    internal bool Feedback { get; set; }
    internal Action<double>? MeasureAnimation { get; set; }
    internal long Count { get; private set; }
    internal bool Transition
    {
        get => transition;
        set { if (transition != value) { transition = value; UpdateSource(); } }
    }
    internal bool Direct
    {
        get => direct;
        set { if (direct != value) { direct = value; UpdateSource(); } }
    }
    internal bool Running { get; private set; }
    internal FrameScheduler(Func<double, bool> render)
    {
        this.render = render;
        clock.Tick += (_, _) => Tick(null);
    }
    internal void Quality(MotionQuality value)
    {
        if (value == quality) return;
        Stop(); quality = value;
    }
    public void Wake()
    {
        if (Running && quality != MotionQuality.Off) return;
        if (!Running) last = Stopwatch.GetTimestamp();
        Running = true;
        // A command still deserves a fresh frame when effects are disabled.
        // Return to the low-frequency playback clock after that frame.
        immediate = quality == MotionQuality.Off;
        UpdateSource();
    }
    void UpdateSource()
    {
        // Turning effects off must never throttle dragging to the 200 ms clock.
        bool frames = Running && (quality != MotionQuality.Off || direct || transition || immediate);
        if (frames != subscribed)
        {
            subscribed = frames;
            pacer.Reset();
            previous = null;
            last = Stopwatch.GetTimestamp();
            if (frames) CompositionTarget.Rendering += Frame;
            else CompositionTarget.Rendering -= Frame;
        }
        clock.IsEnabled = Running && !frames;
    }
    void Frame(object? sender, EventArgs args)
    {
        if (!subscribed || args is not RenderingEventArgs frame) return;
        var time = frame.RenderingTime;
        if (pacer.Take(time, quality, transition || Feedback, direct || immediate)) Tick(time);
    }
    void Tick(TimeSpan? time)
    {
        if (!Running) return;
        var now = Stopwatch.GetTimestamp();
        double dt = time > previous ? (time.Value - previous.Value).TotalSeconds :
            Stopwatch.GetElapsedTime(last, now).TotalSeconds;
        if (previous != null && time != null && (direct || transition || Feedback)) MeasureAnimation?.Invoke(dt);
        previous = time;
        last = now;
        Count++;
        bool wasImmediate = immediate;
        immediate = false;
        if (!render(Clamp(dt, 0, time == null ? .35 : .06)) && !direct && !immediate) Stop();
        else if (wasImmediate) UpdateSource();
    }
    public void Stop()
    {
        if (!Running) return;
        Running = immediate = false;
        UpdateSource();
    }
    public void Dispose() => Stop();
}
