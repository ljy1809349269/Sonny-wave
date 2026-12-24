using NAudio.Wave;
using NAudio.Dsp;
using System.Threading;

namespace SonnyWave;

internal static class Artwork
{
    internal static BitmapSource Decode(Stream stream, int width = 640)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.StreamSource = stream;
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.DecodePixelWidth = width;
        b.EndInit();
        b.Freeze();
        return b;
    }
    internal static (string title, string artist, byte[]? picture) Metadata(string path)
    {
        string title = Path.GetFileNameWithoutExtension(path), artist = "本地音乐";
        byte[]? picture = null;
        try
        {
            using var f = TagLib.File.Create(path, TagLib.ReadStyle.None);
            var tag = f.Tag;
            if (!string.IsNullOrWhiteSpace(tag.Title)) title = tag.Title.Trim();
            if (!string.IsNullOrWhiteSpace(tag.JoinedPerformers)) artist = tag.JoinedPerformers;
            var pic = tag.Pictures.OrderByDescending(p => p.Type == TagLib.PictureType.FrontCover).FirstOrDefault();
            if (pic?.Data.Count is > 0 and <= LocalArtwork.MaxFileBytes) picture = pic.Data.Data;
        }
        catch (Exception) { /* file name and folder art are valid fallbacks */ }
        return (title, artist, picture);
    }
}

// Sample the local stream before gain. No microphone or system loopback.
internal sealed class Meter(ISampleProvider source) : ISampleProvider
{
    public WaveFormat WaveFormat => source.WaveFormat;
    public volatile float Gain;
    readonly Complex[] fft = new Complex[1024];
    static readonly double[] window = Enumerable.Range(0, 1024)
        .Select(i => FastFourierTransform.HannWindow(i, 1024)).ToArray();
    readonly (int Low, int High)[] ranges = FrequencyRanges(source.WaveFormat.SampleRate);
    static (int Low, int High)[] FrequencyRanges(int rate)
    {
        int Edge(int k) => (int)(55 * Pow(220, k / 21.0) * 1024 / rate);
        return Enumerable.Range(0, 21).Select(k =>
        {
            int left = Max(1, Edge(k));
            return (left, Min(512, Max(left + 1, Edge(k + 1))));
        }).ToArray();
    }
    int n;
    long lastRead;
    internal void Pulse() => Interlocked.Exchange(ref lastRead, Environment.TickCount64);
    internal long InactiveMs => Environment.TickCount64 - Interlocked.Read(ref lastRead);
    public readonly float[] Bins = new float[21];
    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        if (read > 0) Pulse();
        int channels = WaveFormat.Channels;
        for (int i = 0; i < read; i++)
        {
            if (i % channels == 0)
            {
                fft[n].X = (float)(buffer[offset + i] * window[n]);
                fft[n++].Y = 0;
                if (n == 1024)
                {
                    FastFourierTransform.FFT(true, 10, fft);
                    for (int k = 0; k < Bins.Length; k++)
                    {
                        var (l, r) = ranges[k];
                        double peak = 0;
                        for (int j = l; j < r; j++) peak = Max(peak, fft[j].X * fft[j].X + fft[j].Y * fft[j].Y);
                        Bins[k] = (float)Clamp((Log10(peak + 1e-10) + 8) / 5.7, 0, 1);
                    }
                    n = 0;
                }
            }
            buffer[offset + i] *= Gain;
        }
        return read;
    }
}

// Tiny original electric-piano study for previewing the widget without a music library.
internal sealed class SeaGlass : WaveStream
{
    const int rate = 44100;
    const double beat = 0.75;
    static readonly int[][] notes = [[48, 55, 59, 64, 67], [45, 52, 55, 60, 64], [41, 48, 52, 57, 60], [43, 50, 57, 59, 62]];
    static readonly int[] melody = [76, 79, 83, 81, 79, 76, 72, 74, 76, 72, 69, 67, 71, 74, 79, 74];
    readonly float[][] bars = new float[4][];
    static float[] Bar(int b)
    {
        var data = new float[rate * 6];
        void Bell(int pitch, double t, double level, double length)
        {
            int start = (int)(rate * t);
            double speed = 2 * PI * 440 * Pow(2, (pitch - 69) / 12.0) / rate;
            for (int i = 0; i + start < data.Length && i < rate * length; i++)
            {
                double x = (double)i / rate;
                double a = i * speed;
                double env = Min(1, x * 50) * Min(1, (length - x) * 6) * Exp(-3.4 * x / length);
                data[i + start] += (float)(level * env * (Sin(a) + .17 * Sin(2.001 * a) + .06 * Sin(3 * a)));
            }
        }
        for (int j = 0; j < 5; j++) Bell(notes[b][j], .043 * j, .065, 5.6);
        for (int j = 0; j < 4; j++) Bell(melody[b * 4 + j], beat * (.5 + 2 * j), .13, 2.7);
        for (int j = 0; j < 8; j++) Bell(notes[b][j % 4] + 12, beat * j, .038, 1.1);
        return data;
    }
    public SeaGlass() { for (int i = 0; i < 4; i++) bars[i] = Bar(i); }
    public override WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
    public override long Length => rate * 4L * 48;
    public override long Position { get; set; }
    public override int Read(byte[] buffer, int offset, int count)
    {
        int got = 0;
        while (got < count && Position < Length)
        {
            int size = rate * 6 * 4, i = (int)(Position / size), k = (int)(Position % size);
            int take = Min(count - got, size - k);
            Buffer.BlockCopy(bars[i % 4], k, buffer, offset + got, take);
            Position += take; got += take;
        }
        return got;
    }
}

// Own a decoder and at most one output. All state transitions run on the UI
// dispatcher. An old completion is identified by its meter, never just a device.
internal sealed class AudioOutput(Action<Action> post, Func<IWavePlayer>? create = null) : IDisposable
{
    const int StallMs = 2400, IdleMs = 15000;
    WaveStream? track;
    OutputPort? port;
    Meter? meter;
    Timer? check;
    double? pausedAt;
    long releaseAt;
    bool disposed;
    internal Action<Exception?>? Ended;
    internal bool Loaded => track != null;
    internal bool Playing => meter != null && port?.State == PlaybackState.Playing;
    internal float[]? Bands => meter?.Bins;
    internal double Seconds => pausedAt ?? track?.CurrentTime.TotalSeconds ?? 0;
    internal double Duration => track?.TotalTime.TotalSeconds ?? 0;
    internal float Volume { get; private set; } = .45f;
    internal bool Muted { get; private set; }
    internal int DeviceOpens { get; private set; }
    internal int Stalls { get; private set; }
    internal void SetMuted(bool muted) { Muted = muted; if (meter != null) meter.Gain = muted ? 0 : Volume; }
    internal void SetVolume(double amount)
    {
        Volume = (float)Clamp(amount, 0, 1);
        if (meter != null) meter.Gain = Muted ? 0 : Volume;
    }

    internal void Load(WaveStream decoded, double resume = 0)
    {
        if (track != null) throw new InvalidOperationException("Previous decoder is still in use.");
        track = decoded;
        if (resume > 0 && resume < Duration - .1) Seek(resume);
    }
    internal void Seek(double seconds)
    {
        if (track == null) return;
        track.CurrentTime = TimeSpan.FromSeconds(seconds);
        if (pausedAt.HasValue) pausedAt = track.CurrentTime.TotalSeconds;
    }

    internal void Pause()
    {
        port?.Pause();
        // A pending device read can still move the decoder after Pause.
        // Keep the displayed playhead stable without blocking the UI or
        // flushing those queued samples. An explicit seek can still move it.
        pausedAt ??= track?.CurrentTime.TotalSeconds;
        check?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    static IWavePlayer OpenDevice() => new WaveOutEvent { DesiredLatency = 96, NumberOfBuffers = 3 };

    internal void Start()
    {
        if (track == null || disposed || Playing) return;
        try
        {
            if (meter == null || port?.State != PlaybackState.Paused)
            {
                var next = new Meter(track.ToSampleProvider()) { Gain = Muted ? 0 : Volume };
                if (port?.Accepts(next.WaveFormat) != true)
                {
                    ClosePort();
                    port = new OutputPort(next.WaveFormat, create?.Invoke() ?? OpenDevice(), Completed);
                    DeviceOpens++;
                }
                meter = next;
            }
            port!.Play(meter);
            pausedAt = null;
            Schedule(StallMs);
        }
        catch { ClosePort(); throw; }
    }

    void Completed(Meter ended, Exception? error) => post(() =>
    {
        if (disposed || meter != ended) return;
        meter = null;
        Retire();
        Ended?.Invoke(error);
    });

    void Schedule(int ms)
    {
        check ??= new Timer(_ => post(Inspect), null, Timeout.Infinite, Timeout.Infinite);
        check.Change(ms, Timeout.Infinite);
    }

    void Inspect()
    {
        if (disposed || port == null) return;
        if (meter == null)
        {
            long idle = releaseAt - Environment.TickCount64;
            if (idle <= 0) ClosePort();
            else Schedule((int)idle);
            return;
        }
        if (!Playing) return;
        // Check actual sample requests. A paused stream or a track at zero
        // volume must not be confused with an endpoint that has stalled.
        long left = StallMs - meter.InactiveMs;
        if (left > 0) { Schedule((int)left); return; }
        Stalls++;
        ClosePort();
        Ended?.Invoke(new TimeoutException("The audio device stopped requesting samples."));
    }

    void Retire()
    {
        if (port == null) return;
        try { port.Detach(); }
        catch { ClosePort(); return; }
        releaseAt = Environment.TickCount64 + IdleMs;
        Schedule(IdleMs);
    }

    internal void ClosePort()
    {
        // Stop monitoring before disposing so a queued inspection cannot restart a closed device.
        check?.Change(Timeout.Infinite, Timeout.Infinite);
        var old = port;
        port = null; meter = null;
        old?.Dispose();
    }

    internal void Rebind(bool play)
    {
        ClosePort();
        if (play) Start();
    }

    internal void Reset()
    {
        var previous = track;
        pausedAt = null;
        track = null;
        if (meter != null) { meter = null; Retire(); }
        try { previous?.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ClosePort();
        Reset();
        check?.Dispose();
        check = null;
    }
}
