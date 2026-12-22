using System.Diagnostics;
using System.Text;

namespace SonnyWave;

// Optional, local, fixed-space counters. No input coordinates, tracks, URIs,
// account names, stack traces or user-supplied strings enter this structure.
internal sealed class SessionDiagnostics
{
    readonly long[] visits = new long[Enum.GetValues<InteractionPhase>().Length];
    readonly InteractionPhase[] history = new InteractionPhase[32];
    int count, next;
    InteractionPhase? last;
    Rect? bounds;
    bool? open;
    long frames, longFrames, openings, reopens, hostChanges, interruptions, playbackFailures, outputChanges;
    long lastClose, peakMemory, peakHandles, lastMeasure;
    double maxMs;
    internal bool Enabled { get; private set; }
    internal void SetEnabled(bool value)
    {
        if (Enabled == value) return;
        Enabled = value;
        Reset();
    }
    internal void Reset()
    {
        Array.Clear(visits); Array.Clear(history);
        count = next = 0;
        last = null; bounds = null; open = null;
        frames = longFrames = openings = reopens = hostChanges = interruptions = playbackFailures = outputChanges = 0;
        lastClose = peakMemory = peakHandles = lastMeasure = 0;
        maxMs = 0;
    }
    internal void Observe(InteractionPhase phase, bool isOpen, Rect host, long now)
    {
        if (!Enabled) return;
        if (phase != last)
        {
            visits[(int)phase]++;
            history[next] = phase;
            next = (next + 1) % history.Length;
            if (count < history.Length) count++;
            last = phase;
        }
        if (bounds is { } before && host.Size != before.Size) hostChanges++;
        bounds = host;
        if (open != isOpen)
        {
            if (open == true) lastClose = now;
            if (isOpen) openings++;
            if (isOpen && lastClose != 0 && Stopwatch.GetElapsedTime(lastClose, now).TotalMilliseconds < 450)
                reopens++;
            open = isOpen;
        }
    }
    internal void OnFrame(double seconds)
    {
        if (!Enabled || seconds <= 0 || !double.IsFinite(seconds)) return;
        frames++;
        maxMs = Max(maxMs, seconds * 1000);
        if (seconds > .05) longFrames++;
    }
    internal void SampleResources()
    {
        if (!Enabled) return;
        long now = Stopwatch.GetTimestamp();
        if (lastMeasure != 0 && Stopwatch.GetElapsedTime(lastMeasure, now).TotalSeconds < 30) return;
        lastMeasure = now;
        try
        {
            using var process = Process.GetCurrentProcess();
            peakMemory = Max(peakMemory, process.PrivateMemorySize64);
            peakHandles = Max(peakHandles, process.HandleCount);
        }
        catch (Exception) { /* Availability of diagnostics must never block the player. */ }
    }
    internal void CaptureInterrupted() { if (Enabled) interruptions++; }
    internal void PlaybackFailed() { if (Enabled) playbackFailures++; }
    internal void OutputChanged() { if (Enabled) outputChanges++; }

    internal string Summary => !Enabled ? "当前只导出基础事件日志。" :
        $"展开 {openings} 次 · 快速重开 {reopens} 次 · 慢帧 {longFrames} 次";
    internal void AppendTo(StringBuilder text)
    {
        if (!Enabled) return;
        text.AppendLine("[Session counters]");
        text.AppendLine(FormattableString.Invariant($"animatedFrames={frames} over50ms={longFrames} maxMs={maxMs:F1}"));
        text.AppendLine($"opens={openings} quickReopens={reopens} resizes={hostChanges} captureLoss={interruptions}");
        text.AppendLine($"playbackFailures={playbackFailures} outputChanges={outputChanges} peakPrivateMiB={peakMemory / 1048576} peakHandles={peakHandles}");
        foreach (InteractionPhase phase in Enum.GetValues<InteractionPhase>())
            text.AppendLine($"{phase}={visits[(int)phase]}");
        text.Append("lastTransitions=");
        for (int i = 0; i < count; i++)
        {
            if (i > 0) text.Append(',');
            text.Append(history[(next - count + i + history.Length) % history.Length]);
        }
        text.AppendLine();
    }
}
