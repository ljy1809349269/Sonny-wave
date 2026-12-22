using System.Text.Json;
using System.Text.Json.Serialization;

namespace SonnyWave;

// A settings file from a later version may contain extra fields. Settings.Additional
// preserves them across updates. Unreadable input is never replaced with defaults.
internal sealed class SettingsStore(string root)
{
    readonly string file = Path.Combine(root, "settings.json");
    readonly string backup = Path.Combine(root, "settings.json.bak");
    static readonly JsonSerializerOptions Options = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    string? previous;
    // Some early clients wrote a smaller but valid file over a newer one.
    // A secondary snapshot may contribute only missing visual fields. Never
    // re-enable login, linking, sync, diagnostics or personal identity from it.
    sealed record LegacyPair(byte[] Primary, byte[] Backup);
    LegacyPair? legacy;
    internal bool ReadOnly { get; private set; }

    internal static Settings Parse(byte[] data)
    {
        var value = JsonSerializer.Deserialize<Settings>(data, Options) ?? throw new InvalidDataException();
        if (value.Files == null || value.Files.Any(string.IsNullOrWhiteSpace) ||
            !double.IsFinite(value.Volume) || !double.IsFinite(value.Zoom) || !double.IsFinite(value.Time) ||
            double.IsInfinity(value.Left) || double.IsInfinity(value.Top)) throw new InvalidDataException();
        if (!double.IsFinite(value.QueueTime) || value.QueueTime < 0) value.QueueTime = 0;
        value.ScrollPositions = (value.ScrollPositions ?? []).Where(p => double.IsFinite(p.Value) && p.Value >= 0).Take(200).ToDictionary();
        if (!double.IsFinite(value.GlassOpacity)) value.GlassOpacity = 1;
        value.GlassOpacity = Math.Clamp(value.GlassOpacity, .45, 1);
        if (!Enum.IsDefined(value.Motion)) value.Motion = MotionQuality.Smooth;
        if (!Enum.IsDefined(value.Layout)) value.Layout = PlayerLayout.Full;
        if (value.Layout == PlayerLayout.HoverVinyl) value.Cd = false;
        return value;
    }

    internal Settings Load()
    {
        try
        {
            var data = SafeFiles.Read(file);
            if (data == null && File.Exists(backup)) throw new InvalidDataException();
            var result = data == null ? new Settings() : Parse(data);
            previous = SafeFiles.Digest(data);
            legacy = data == null ? null : ReadLegacyPair(data, result);
            return result;
        }
        catch (Exception)
        {
            ReadOnly = true;
            foreach (var source in new[] { backup, Path.Combine(root, "Recovery", "settings.json") })
            {
                try { if (SafeFiles.Read(source) is byte[] data) return Parse(data); }
                catch (Exception) { }
            }
            return new();
        }
    }

    LegacyPair? ReadLegacyPair(byte[] primary, Settings result)
    {
        try
        {
            if (!File.Exists(backup) || File.GetLastWriteTimeUtc(backup) <= File.GetLastWriteTimeUtc(file)) return null;
            using var input = JsonDocument.Parse(primary);
            bool Present(string name) => input.RootElement.TryGetProperty(name, out _);
            if (!Present(nameof(Settings.Files)) || !Present(nameof(Settings.Volume)) || !Present(nameof(Settings.Zoom)) ||
                Present(nameof(Settings.Layout)) || Present(nameof(Settings.Motion)) || Present(nameof(Settings.QueueIndex)) ||
                Present(nameof(Settings.QueueTime)) || Present(nameof(Settings.QueueCleared))) return null;
            var bytes = SafeFiles.Read(backup);
            if (bytes == null) return null;
            var saved = Parse(bytes);
            using var alternate = JsonDocument.Parse(bytes);
            bool Has(string name) => alternate.RootElement.TryGetProperty(name, out _);
            if (!Has(nameof(Settings.Layout)) || !Has(nameof(Settings.Motion)) ||
                !Has(nameof(Settings.QueueIndex)) || !Has(nameof(Settings.QueueTime))) return null;
            // Never let a recovered layout override an explicitly selected CD.
            if (!result.Cd || saved.Layout != PlayerLayout.HoverVinyl) result.Layout = saved.Layout;
            result.Motion = saved.Motion;
            bool Missing(string name) => !Present(name) && Has(name);
            if (Missing(nameof(Settings.GlassOpacity))) result.GlassOpacity = saved.GlassOpacity;
            if (Missing(nameof(Settings.LockPosition))) result.LockPosition = saved.LockPosition;
            if (Missing(nameof(Settings.SnapEdges))) result.SnapEdges = saved.SnapEdges;
            if (Missing(nameof(Settings.TintFromArt))) result.TintFromArt = saved.TintFromArt;
            if (Missing(nameof(Settings.SaveEnergy))) result.SaveEnergy = saved.SaveEnergy;
            if (Missing(nameof(Settings.ScrollPositions))) result.ScrollPositions = saved.ScrollPositions;
            if (Missing(nameof(Settings.Muted)) && saved.Muted) result.Muted = true;
            return new(primary, bytes);
        }
        catch { return null; }
    }

    // A pre-queue build can leave a valid old settings file alongside a newer
    // RC backup. Only fill missing playback fields from the protected snapshot,
    // and only when both the original queue slot and the song ID still match.
    internal bool RecoverQueuePosition(Settings current, IReadOnlyList<Song> queue)
    {
        if (ReadOnly || previous == null || current.QueueCleared || queue.Count == 0) return false;
        try
        {
            var prefix = Path.Combine(root, "Recovery", "before-history-v2.settings.json");
            bool historical = File.Exists(prefix) || File.Exists(prefix + ".bak");
            var copy = historical ? SafeFiles.Read(prefix + ".bak") : legacy?.Backup;
            var primary = historical ? SafeFiles.Read(prefix) : legacy?.Primary;
            if (copy == null || File.GetLastWriteTimeUtc(backup) <= File.GetLastWriteTimeUtc(file) ||
                SafeFiles.Digest(copy) != SafeFiles.Digest(SafeFiles.Read(backup))) return false;
            if (primary == null || SafeFiles.Digest(primary) != previous ||
                SafeFiles.Digest(SafeFiles.Read(file)) != previous) return false;
            using var original = JsonDocument.Parse(primary);
            if (original.RootElement.TryGetProperty(nameof(Settings.QueueIndex), out _) ||
                original.RootElement.TryGetProperty(nameof(Settings.QueueTime), out _) ||
                original.RootElement.TryGetProperty(nameof(Settings.QueueCleared), out _)) return false;
            var saved = Parse(copy);
            using var candidate = JsonDocument.Parse(copy);
            if (!candidate.RootElement.TryGetProperty(nameof(Settings.QueueIndex), out _) ||
                !candidate.RootElement.TryGetProperty(nameof(Settings.QueueTime), out _) ||
                saved.QueueCleared || (uint)saved.QueueIndex >= queue.Count || string.IsNullOrEmpty(saved.CloudSong)) return false;
            var entry = queue[saved.QueueIndex];
            if (!entry.Cloud || entry.Id != saved.CloudSong) return false;
            current.QueueIndex = saved.QueueIndex;
            current.QueueTime = saved.QueueTime;
            current.CloudSong = saved.CloudSong;
            return true;
        }
        catch (Exception) { return false; }
    }

    internal static byte[] Export(Settings value)
    {
        // Export only the settings understood by this version. Never include unknown
        // extension properties, which may belong to another version or integration.
        var copy = Parse(JsonSerializer.SerializeToUtf8Bytes(value, Options));
        copy.Additional = null;
        return JsonSerializer.SerializeToUtf8Bytes(copy, Options);
    }

    internal bool Save(Settings value)
    {
        if (ReadOnly || previous == null) return false;
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
            var digest = SafeFiles.Digest(bytes);
            if (digest == previous) return true;
            if (SafeFiles.Digest(SafeFiles.Read(file)) != previous)
            {
                ReadOnly = true;
                return false;
            }
            if (legacy is { } pair)
            {
                if (SafeFiles.Digest(SafeFiles.Read(backup)) != SafeFiles.Digest(pair.Backup))
                {
                    ReadOnly = true;
                    return false;
                }
                var recovery = Path.Combine(root, "Recovery", "before-1.0.0.settings.json");
                SafeFiles.Preserve(recovery, pair.Primary);
                SafeFiles.Preserve(recovery + ".bak", pair.Backup);
            }
            SafeFiles.Put(file, bytes, backup);
            legacy = null;
            previous = digest;
            return true;
        }
        catch (Exception) { return false; }
    }
}
