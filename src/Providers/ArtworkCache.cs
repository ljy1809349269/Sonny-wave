using System.Threading;

namespace SonnyWave;

// Count backing compressed bytes as well as pixels. Only validated public images reach disk.
internal sealed class ArtworkCache(long limit = 16 * 1024 * 1024, int countLimit = 24)
{
    internal CoverStore? Disk { get; set; }
    sealed record Entry(Uri Key, BitmapSource Image, long Size);
    readonly LinkedList<Entry> lru = new();
    readonly Dictionary<Uri, LinkedListNode<Entry>> index = [];
    readonly SharedRequest<(Uri Url, int Epoch), BitmapSource> pending = new();
    long size;
    int epoch;
    internal long Bytes { get { lock (index) return size; } }
    internal int Count { get { lock (index) return index.Count; } }

    internal Task<BitmapSource> Load(Uri address, Func<CancellationToken, Task<byte[]>> fetch, CancellationToken ct, int width = 640)
    {
        ct.ThrowIfCancellationRequested();
        int generation;
        lock (index)
        {
            if (index.TryGetValue(address, out var node))
            {
                lru.Remove(node); lru.AddFirst(node);
                return Task.FromResult(node.Value.Image);
            }
            generation = epoch;
        }
        return pending.Run((address, generation), async token =>
        {
            var disk = Disk;
            int stamp = disk?.Epoch ?? 0;
            var bytes = disk == null ? null : await Task.Run(() => disk.Read(address), token).ConfigureAwait(false);
            BitmapSource Decode(byte[] data)
            {
                using var stream = new MemoryStream(data, false);
                return Artwork.Decode(stream, width);
            }
            BitmapSource? image = null;
            if (bytes != null)
            {
                try { image = await Task.Run(() => Decode(bytes), token).ConfigureAwait(false); }
                catch (Exception) when (!token.IsCancellationRequested) { }
            }
            if (image == null || bytes == null)
            {
                bytes = await fetch(token).ConfigureAwait(false);
                image = await Task.Run(() => Decode(bytes), token).ConfigureAwait(false);
                if (disk != null && generation == epoch && !token.IsCancellationRequested)
                    await Task.Run(() => disk.Save(address, bytes, stamp), token).ConfigureAwait(false);
            }
            long cost = bytes.Length + (long)image.PixelWidth * image.PixelHeight * Max(4, (image.Format.BitsPerPixel + 7) / 8);
            lock (index)
            {
                if (generation != epoch || token.IsCancellationRequested || cost > limit || countLimit < 1) return image;
                if (index.TryGetValue(address, out var existing)) return existing.Value.Image;
                while (size + cost > limit || lru.Count >= countLimit)
                {
                    var old = lru.Last!.Value;
                    lru.RemoveLast(); index.Remove(old.Key); size -= old.Size;
                }
                var item = new Entry(address, image, cost);
                index.Add(address, lru.AddFirst(item));
                size += cost;
            }
            return image;
        }, ct);
    }

    internal void Clear()
    {
        lock (index)
        {
            ++epoch;
            lru.Clear(); index.Clear(); size = 0;
        }
    }
}
