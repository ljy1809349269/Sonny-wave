using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using Drawing = System.Drawing;

namespace SonnyWave;

// A whole album often shares one large file. Hold just the last frozen,
// downscaled surface and never copy local album artwork to disk.
internal sealed class LocalArtwork
{
    internal const int MaxFileBytes = 16 * 1024 * 1024;
    const int Edge = 640;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly object sync = new();
    int generation;
    string? key;
    BitmapSource? cached;
    internal long Bytes
    {
        get { lock (sync) return cached == null ? 0 : 4L * cached.PixelWidth * cached.PixelHeight; }
    }
    internal void Clear()
    {
        lock (sync) { generation++; key = null; cached = null; }
    }

    internal async Task<BitmapSource?> Load(string audio, byte[]? picture, CancellationToken token)
    {
        int epoch;
        lock (sync) epoch = generation;
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(4), token).ConfigureAwait(false)) return null;
        try
        {
            return await Task.Run(() => LoadCore(audio, picture, epoch, token), token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    BitmapSource? LoadCore(string audio, byte[]? picture, int epoch, CancellationToken token)
    {
        BitmapSource? Read(string id, Func<Stream> open)
        {
            token.ThrowIfCancellationRequested();
            lock (sync) if (key == id && cached != null) return cached;
            try
            {
                using var data = open();
                if (data.Length is <= 0 or > MaxFileBytes) return null;
                var image = Decode(data);
                token.ThrowIfCancellationRequested();
                if (image != null)
                    lock (sync) if (generation == epoch) { key = id; cached = image; }
                return image;
            }
            catch (Exception) when (!token.IsCancellationRequested) { return null; }
        }

        if (picture is { Length: > 0 and <= MaxFileBytes })
        {
            var embedded = Read("tag:" + SafeFiles.Digest(picture), () => new MemoryStream(picture, false));
            if (embedded != null) return embedded;
        }
        var folder = Path.GetDirectoryName(audio);
        if (folder == null) return null;
        foreach (var name in new[] { "cover.jpg", "cover.png", "folder.jpg", "folder.png" })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(Path.Combine(folder, name));
                if (!info.Exists || info.Length is <= 0 or > MaxFileBytes) continue;
                var id = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
                var image = Read(id, () => info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                if (image != null) return image;
            }
            catch (Exception) when (!token.IsCancellationRequested) { /* Try the next sibling file. */ }
        }
        return null;
    }

    // Decode local files outside BitmapImage.EndInit. Send WPF only premultiplied
    // pixels with no file handle, managed image stream or decoder still attached.
    static BitmapSource? Decode(Stream stream)
    {
        using var original = Drawing.Image.FromStream(stream, false, false);
        if (original.Width < 1 || original.Height < 1 || (long)original.Width * original.Height > 64_000_000) return null;
        double scale = Min(1, Edge / (double)Max(original.Width, original.Height));
        int width = Max(1, (int)Round(original.Width * scale)), height = Max(1, (int)Round(original.Height * scale));
        const System.Drawing.Imaging.PixelFormat format = System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
        using var scaled = new Drawing.Bitmap(width, height, format);
        var rect = new Drawing.Rectangle(0, 0, width, height);
        using (var canvas = Drawing.Graphics.FromImage(scaled))
        using (var edges = new ImageAttributes())
        {
            edges.SetWrapMode(WrapMode.TileFlipXY);
            canvas.CompositingMode = CompositingMode.SourceCopy;
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
            canvas.DrawImage(original, rect, 0, 0, original.Width, original.Height, Drawing.GraphicsUnit.Pixel, edges);
        }
        var pixels = scaled.LockBits(rect, ImageLockMode.ReadOnly, format);
        try
        {
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null,
                pixels.Scan0, checked(height * pixels.Stride), pixels.Stride);
            image.Freeze();
            return image;
        }
        finally { scaled.UnlockBits(pixels); }
    }
}
