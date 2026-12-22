using System.Security.Cryptography;
using System.Text;

namespace SonnyWave;

// Own exactly the SHA-256-named public artwork files in Cache/Covers. Private avatars,
// signed audio addresses, cookies and audio bytes are never sent to this store.
internal sealed class CoverStore(string root, long budget = 100L * 1024 * 1024, ProfileStorage? location = null)
{
    readonly string cache = location?.Area ?? Path.Combine(root, "Cache");
    readonly string directory = location?.Covers ?? Path.Combine(root, "Cache", "Covers");
    readonly object gate = new();
    internal static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);
    int epoch;
    internal int Epoch => System.Threading.Volatile.Read(ref epoch);
    // Bound both tiny thumbnails and compressed-bytes usage. Last write
    // defines freshness. A read may renew priority, never freshness.
    internal const int FileLimit = 2048;
    bool SafeDir(bool create)
    {
        if (location is { Custom: true } && !location.Owned()) return false;
        foreach (var folder in new[] { root, cache, directory })
        {
            if (!Directory.Exists(folder))
            {
                if (!create) return false;
                Directory.CreateDirectory(folder);
            }
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }
    string FilePath(Uri url) => Path.Combine(directory, Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri))) + ".cover");
    static bool Safe(FileInfo file) => file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
        file.Name.Length == 70 && file.Name.EndsWith(".cover", StringComparison.Ordinal) && file.Name.Take(64).All(char.IsAsciiHexDigit);

    internal byte[]? Read(Uri address)
    {
        lock (gate)
        {
            try
            {
                if (!SafeDir(false)) return null;
                var file = new FileInfo(FilePath(address));
                if (!Safe(file) || file.Length is < 1 or > 5242880 || DateTime.UtcNow - file.LastWriteTimeUtc > Lifetime) return null;
                var bytes = File.ReadAllBytes(file.FullName);
                try { file.LastAccessTimeUtc = DateTime.UtcNow; }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
                return bytes;
            }
            catch { return null; }
        }
    }

    internal void Save(Uri address, byte[] bytes, int epoch)
    {
        lock (gate)
        {
            try
            {
                if (epoch != Epoch || bytes.Length is 0 or > 5242880 || bytes.Length > budget || !SafeDir(true)) return;
                var file = new FileInfo(FilePath(address));
                if (file.Exists && !Safe(file)) return;
                SafeFiles.PutCache(file.FullName, bytes);
                TrimLocked(false, file.Name);
            }
            catch { /* Broken or read-only cache cannot prevent playback. */ }
        }
    }
    internal long Size()
    {
        lock (gate)
        {
            try { return SafeDir(false) ? new DirectoryInfo(directory).EnumerateFiles("*.cover").Where(Safe).Sum(f => f.Length) : 0; }
            catch { return 0; }
        }
    }
    internal void Trim(bool all = false)
    {
        lock (gate)
        {
            if (all) System.Threading.Interlocked.Increment(ref epoch);
            TrimLocked(all, null);
        }
    }

    void TrimLocked(bool all, string? newest)
    {
        if (!SafeDir(false)) return;
        long kept = 0;
        int count = 0;
        var now = DateTime.UtcNow;
        var files = new DirectoryInfo(directory).EnumerateFiles("*.cover").Where(Safe)
            .OrderByDescending(x => x.Name == newest)
            .ThenByDescending(x => x.LastAccessTimeUtc > x.LastWriteTimeUtc ? x.LastAccessTimeUtc : x.LastWriteTimeUtc)
            .ThenByDescending(x => x.LastWriteTimeUtc);
        foreach (var file in files)
        {
            if (all || file.Length is < 1 or > 5242880 || kept + file.Length > budget ||
                now - file.LastWriteTimeUtc > Lifetime || count >= FileLimit)
            {
                try { file.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            else { kept += file.Length; count++; }
        }
    }
}
