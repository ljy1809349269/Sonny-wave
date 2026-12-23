using System.Text;

namespace SonnyWave;

// Closed vocabulary. Never accepts exception messages, song names, file paths, URLs or credentials.
internal enum AppEvent
{
    LibraryMigrated, LibraryReadOnly, LibraryWriteFailed, SettingsReadOnly, SettingsWriteFailed,
    DesktopUnavailable, CacheCleanupFailed, ImportFailed, PlaybackFailed, LinkLost, AccountRefreshFailed,
    OutputChanged, OutputUnavailable, SessionResumed, DesktopAttached, LinkConnected, SyncFailed, AppStarted, AppClosed,
    MediaControlsUnavailable
}

internal sealed class EventLog(string root)
{
    internal const int Limit = 64 * 1024;
    readonly object gate = new();
    readonly string path = Path.Combine(root, "events.log");

    IEnumerable<string> Records()
    {
        foreach (string file in new[] { path + ".1", path })
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > Limit || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (string line in File.ReadLines(file))
            {
                if (line.Length is < 22 or > 80 || line[20] != ' ' ||
                    !DateTime.TryParseExact(line[..20], "yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out _) ||
                    !Enum.TryParse<AppEvent>(line[21..], out var value) || !Enum.IsDefined(value) || value.ToString() != line[21..]) continue;
                yield return line;
            }
        }
    }
    internal bool Interrupted()
    {
        try
        {
            lock (gate) return Records().LastOrDefault(x => x.EndsWith(" AppStarted") || x.EndsWith(" AppClosed"))?.EndsWith(" AppStarted") == true;
        }
        catch { return false; }
    }

    internal void Export(string destination, SessionDiagnostics? session = null)
    {
        // Validate every line again. Even a manually modified log can export only
        // UTC timestamps and the defined event vocabulary.
        lock (gate)
        {
            var text = new StringBuilder("Sonny wave " + ReleaseInfo.Version + "  UTC\n");
            foreach (string line in Records()) text.AppendLine(line);
            session?.AppendTo(text);
            SafeFiles.Put(destination, Encoding.UTF8.GetBytes(text.ToString()));
        }
    }

    internal void Expire()
    {
        lock (gate)
        {
            foreach (string file in new[] { path, path + ".1" })
            {
                var info = new FileInfo(file);
                if (info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromDays(30)) info.Delete();
            }
        }
    }
    internal void Record(AppEvent item)
    {
        if (!Enum.IsDefined(item)) return;
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(root);
                string entry = FormattableString.Invariant($"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ} {item}\n");
                if (File.Exists(path))
                {
                    var file = new FileInfo(path);
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                    if (file.Length + entry.Length > Limit) File.Move(path, path + ".1", true);
                }
                File.AppendAllText(path, entry, Encoding.ASCII);
            }
            catch (Exception) { /* Diagnostics cannot block the player. */ }
        }
    }
}
