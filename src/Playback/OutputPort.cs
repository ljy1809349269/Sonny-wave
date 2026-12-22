using NAudio.Wave;

namespace SonnyWave;

// The OS device may serve several decoders, but only once its previous worker
// has actually returned. Never send a completion for a track that was detached.
internal sealed class OutputPort : ISampleProvider, IDisposable
{
    readonly IWavePlayer device;
    readonly Action<Meter, Exception?> complete;
    readonly object sync = new();
    Meter? current;
    bool ready = true, faulted;
    public WaveFormat WaveFormat { get; }
    internal PlaybackState State => device.PlaybackState;

    internal OutputPort(WaveFormat format, IWavePlayer device, Action<Meter, Exception?> complete)
    {
        this.device = device;
        this.complete = complete;
        WaveFormat = format;
        device.PlaybackStopped += Stopped;
        try { device.Init(this); }
        catch { Dispose(); throw; }
    }

    internal bool Accepts(WaveFormat format)
    {
        lock (sync) return ready && !faulted && WaveFormat.Equals(format);
    }

    internal void Play(Meter next)
    {
        lock (sync)
        {
            if (!ready && current != next) throw new InvalidOperationException("Audio output still in use.");
            current = next;
            ready = false;
        }
        next.Pulse();
        device.Play();
    }

    internal void Pause() => device.Pause();

    public int Read(float[] buffer, int offset, int count)
    {
        lock (sync) return current?.Read(buffer, offset, count) ?? 0;
    }

    void Stopped(object? sender, StoppedEventArgs e)
    {
        Meter? ended;
        lock (sync)
        {
            ended = current;
            current = null;
            ready = true;
            faulted |= e.Exception != null;
        }
        if (ended != null) complete(ended, e.Exception);
    }

    internal void Detach()
    {
        // Synchronize with Read before disposing a decoder. Stop must never
        // run under this lock because a driver may call back during reset.
        lock (sync) current = null;
        device.Stop();
    }

    public void Dispose()
    {
        device.PlaybackStopped -= Stopped;
        try { Detach(); } catch { }
        try { device.Dispose(); } catch { }
    }
}
