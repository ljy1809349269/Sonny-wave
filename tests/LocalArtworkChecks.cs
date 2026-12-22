using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using SonnyWave;

internal static class LocalArtworkChecks
{
    static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    static async Task Until(Func<bool> predicate, string name)
    {
        var clock = Stopwatch.StartNew();
        while (!predicate() && clock.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(20);
        Require(predicate(), name);
    }

    sealed class SlowSource(BitmapSource replacement) : ITrackProvider
    {
        internal readonly TaskCompletionSource<BitmapSource?> Stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<BitmapSource?> Late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Old;
        public Task<BitmapSource?> Picture(Song song, CancellationToken ct) => Task.FromResult<BitmapSource?>(null);
        public Task<LoadedTrack?> OpenSong(Song song, MusicAccount? account, CancellationToken ct) =>
            Task.FromResult<LoadedTrack?>(null);
        public Task<LoadedTrack> OpenFile(string? file, CancellationToken ct) =>
            Task.FromResult(new LoadedTrack(new SeaGlass(), file!, "Test", null, LocalCover: token =>
            {
                if (file == "stuck") return Stuck.Task;
                if (file == "slow") { Old = token; return Late.Task; }
                return Task.FromResult<BitmapSource?>(replacement);
            }));
    }

    static async Task Playback(Widget w, BitmapSource old, BitmapSource current)
    {
        var source = new SlowSource(current);
        using var player = new Player(a => w.Dispatcher.BeginInvoke(a), source);
        player.SetVolume(0); player.SetMuted(true);
        player.Files = ["stuck", "slow", "current"];
        await player.Open(0, true).WaitAsync(TimeSpan.FromSeconds(3));
        await Until(() => player.Seconds > .3, "blocked decoder held back audio");
        Require(player.Playing && !player.Busy && player.Cover == null && !source.Stuck.Task.IsCompleted, "stuck cover");
        await player.Skip(1).WaitAsync(TimeSpan.FromSeconds(3));
        Require(player.Playing && player.Title == "slow" && player.Cover == null, "second track not started");
        await player.Skip(1);
        await Until(() => player.Cover == current, "current cover did not appear");
        source.Late.SetResult(old);
        await Task.Delay(180);
        Require(source.Old.IsCancellationRequested && player.Playing && player.Title == "current" &&
            player.Cover == current && player.Muted && player.Volume == 0, "stale cover changed new song");
        Console.WriteLine("OK muted audio progresses with a blocked picture, skips cancel late pictures");
    }

    internal static async Task Run(Widget w)
    {
        string folder = Path.GetFullPath(Path.Combine(".check", "localthumbs-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        string wave = Path.Combine(folder, "quarter.wav"), cover = Path.Combine(folder, "cover.png");
        using (var writer = new WaveFileWriter(wave, new WaveFormat(44100, 16, 1)))
        {
            var samples = new byte[44100 / 2];
            writer.Write(samples, 0, samples.Length);
        }
        File.Copy("assets/SeaGlass.png", cover);
        var cache = new LocalArtwork();
        var first = await cache.Load(wave, null, default);
        Require(first is { IsFrozen: true, PixelWidth: <= 640, PixelHeight: <= 640 } &&
            cache.Bytes == 4L * first.PixelWidth * first.PixelHeight, "downsampled CPU surface");
        for (int i = 0; i < 512; i++)
            Require(first == await cache.Load(wave, null, default), "unchanged cover decoded again");
        using (var exclusive = File.Open(cover, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        File.SetLastWriteTimeUtc(cover, File.GetLastWriteTimeUtc(cover).AddSeconds(3));
        var replaced = await cache.Load(wave, null, default);
        Require(replaced != first && replaced != null, "changed cover not refreshed");
        var tag = File.ReadAllBytes(cover);
        var embedded = await cache.Load(wave, tag, default);
        Require(embedded != null && embedded != replaced && embedded == await cache.Load(wave, tag.ToArray(), default),
            "embedded art not reused");
        File.WriteAllBytes(Path.Combine(folder, "cover.jpg"), [1, 2, 3]);
        var fallback = await cache.Load(wave, [4, 5], default);
        Require(fallback != null && fallback != embedded, "bad tag or JPEG blocked PNG");
        File.Move(cover, Path.Combine(folder, "folder.png"));
        using (var huge = File.Open(cover, FileMode.CreateNew)) huge.SetLength(LocalArtwork.MaxFileBytes + 1);
        Require(await cache.Load(wave, null, default) != null, "oversized sibling blocked valid artwork");
        try { await cache.Load(wave, null, new CancellationToken(true)); throw new Exception("ignored cancellation"); }
        catch (OperationCanceledException) { }
        cache.Clear();
        Require(cache.Bytes == 0, "memory cover survived clearing");
        Console.WriteLine("OK 512 local cover reuses, unlocked, refreshed, tag and folder fallback, cap and clear");
        await Playback(w, first!, replaced!);

        string tagged = Path.Combine(folder, "tagged.wav");
        File.Copy(wave, tagged);
        using (var file = TagLib.File.Create(tagged))
        {
            file.Tag.Title = "专辑封面"; file.Tag.Performers = ["演唱者"];
            file.Tag.Pictures = [new TagLib.Picture("assets/SeaGlass.png")];
            file.Save();
        }
        using var p = new Player(a => w.Dispatcher.BeginInvoke(a));
        p.SetVolume(0); p.SetMuted(true); p.Files = [tagged];
        await p.Open(0, false);
        await Until(() => p.Cover != null, "paused tag missing");
        Require(!p.Playing && !p.Busy && p.Title == "专辑封面" && p.Artist == "演唱者", "paused tags");
        var songs = Enumerable.Range(1, 32).Select(i => new Song("Test " + i, "Local", "Study", i.ToString(), wave)).ToList();
        int last = -1, advances = 0;
        BitmapSource? shared = null;
        bool lost = false;
        p.Changed += () =>
        {
            if (!p.Playing || p.CurrentCloud == null || p.Cover == null) return;
            shared ??= p.Cover;
            if (p.Cover != shared || p.Volume != 0 || !p.Muted) lost = true;
            if (last != p.CloudIndex) { last = p.CloudIndex; advances++; }
        };
        await p.PlayList(songs, 0);
        await Until(() => advances >= 8, "short tracks failed to advance with covers");
        Require(!lost && p.CloudQueue?.Count == 32 && shared != null && p.LocalCovers?.Bytes > 0 && p.DeviceUsage == (1, 0),
            "cover reuse or queue integrity");
        await p.Toggle();
        p.LocalCovers!.Clear();
        Require(!p.Playing && p.Cover == shared && p.LocalCovers.Bytes == 0, "clear disturbed current art");
        Console.WriteLine("OK tagged WAV while paused, 8 successive real decoder starts, shared picture and queue intact");
    }
}
