using Microsoft.Web.WebView2.Core;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SonnyWave;

internal record StorageReport(long Library, long Preferences, long Profile, long Cache, long Script, bool Partial, long Backups = 0, long Diagnostics = 0, long Artwork = 0)
{
    public long Total => Library + Preferences + Profile + Backups + Diagnostics + Artwork;
    public long Clearable => Cache + Script + Artwork;
    public long Other => Max(0, Profile - Cache - Script);
    public static string Size(long n) => n switch
    {
        <= 0 => "0 B",
        < 1024 => $"{n} B",
        < 1048576 => $"{n / 1024d:0.#} KB",
        < 1073741824 => $"{n / 1048576d:0.##} MB",
        _ => $"{n / 1073741824d:0.##} GB"
    };
    public bool ShouldClean(int mb) => mb is 64 or 128 or 256 && Cache + Script >= mb * 1048576L;
}

internal sealed class AppStorage
{
    internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sonny wave");
    readonly string root;
    internal readonly CoverStore CoverFiles;
    internal readonly ProfileStorage Location;
    internal readonly string LocationMessage;
    internal ProfileStorage Choice { get; private set; }
    internal AppStorage(string root)
    {
        this.root = root;
        Location = CacheMigration.Open(root, Distribution.LocalUpdate.Root, out LocationMessage);
        try { Choice = ProfileStorage.Read(root); } catch { Choice = Location; }
        CoverFiles = new CoverStore(root, location: Location);
    }
    internal void ChooseDirectory(string path)
    {
        var active = ProfileStorage.Read(root);
        if (active.Custom && !Location.Custom && LocalFolders.Same(path,Location.Standard))
        {
            // An unavailable custom volume must never be erased or written to.
            Location.Save();
            Choice = Location;
            return;
        }
        Choice = active.Request(path, Distribution.LocalUpdate.Root);
    }
    internal string Root => root;
    internal string Web => Location.Web;
    internal const string QQProfile = "SonnyQQ";
    internal string QQProfilePath => Path.Combine(Web, "EBWebView", "WV2Profile_sonnyqq");
    internal string ProfilePath => Path.Combine(Web, "EBWebView", "WV2Profile_sonnymusic");
    static bool Link(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    static bool Safe(string path) => Directory.Exists(path) && !Link(path);
    internal StorageReport Measure()
    {
        long bytes = 0, cache = 0, script = 0;
        string[] profiles = [ProfilePath, QQProfilePath];
        var cachePaths = profiles.Select(p => Path.Combine(p, "Cache") + Path.DirectorySeparatorChar).ToArray();
        var scripts = profiles.Select(p => Path.Combine(p, "Code Cache") + Path.DirectorySeparatorChar).ToArray();
        bool partial = false;
        long FileSize(string file)
        {
            try { return File.Exists(file) && !Link(file) ? new FileInfo(file).Length : 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { partial = true; return 0; }
        }
        void Count(string path)
        {
            try
            {
                if (!Safe(path)) { partial = true; return; }
                foreach (var file in Directory.EnumerateFiles(path))
                {
                    long n = FileSize(file);
                    bytes += n;
                    if (cachePaths.Any(prefix => file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) cache += n;
                    else if (scripts.Any(prefix => file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) script += n;
                }
                foreach (var folder in Directory.EnumerateDirectories(path)) Count(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { partial = true; }
        }
        if (Directory.Exists(root) && !Safe(root)) return new(0, 0, 0, 0, 0, true);
        if (Location.Custom && !Location.Owned()) partial = true;
        else if (Directory.Exists(Web)) Count(Web);
        long Sum(params string[] files) => files.Sum(file => FileSize(Path.Combine(root, file)));
        long db = Sum("library.db", "library.db-wal", "library.db-shm", "library.db-journal");
        long legacy = Sum("library.json");
        long backups = Sum("settings.json.bak") + (db > 0 ? legacy : 0);
        var recovery = Path.Combine(root, "Recovery");
        if (Safe(recovery))
            backups += Sum("Recovery/library.json", "Recovery/settings.json", "Recovery/library.migrated", "Recovery/before-rc.db",
                "Recovery/before-rc.settings.json", "Recovery/before-rc.library.json", "Recovery/before-history-v2.db",
                "Recovery/before-history-v2.settings.json", "Recovery/before-history-v2.settings.json.bak", "Recovery/before-history-v2.library.json",
                "Recovery/before-1.0.0.profile.zip", "Recovery/before-1.0.0.zip",
                "Recovery/before-1.0.0.settings.json", "Recovery/before-1.0.0.settings.json.bak");
        if (Safe(recovery))
        {
            try { backups += Directory.EnumerateFiles(recovery, "before-restore-*.zip").Sum(FileSize); }
            catch (Exception) { partial = true; }
        }
        long logs = Sum("events.log", "events.log.1");
        return new(db > 0 ? db : legacy, Sum("settings.json"), bytes, cache, script, partial, backups, logs, CoverFiles.Size());
    }

    // The browser owns all profile files. Never delete directories or clear cookies / site data.
    internal async Task ClearWebCache(Window owner)
    {
        if (!Safe(root) || !Location.Owned() || !Safe(Web) || !Safe(Path.Combine(Web, "EBWebView"))) throw new IOException();
        var hwnd = new WindowInteropHelper(owner).EnsureHandle();
        var env = await CoreWebView2Environment.CreateAsync(null, Web);
        foreach (var (path, name) in new[] { (ProfilePath, "SonnyMusic"), (QQProfilePath, QQProfile) })
        {
            if (!Safe(path)) continue;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = name;
            var controller = await env.CreateCoreWebView2ControllerAsync(hwnd, options);
            try
            {
                controller.IsVisible = false;
                var profile = controller.CoreWebView2.Profile;
                if (!string.Equals(profile.ProfileName, name, StringComparison.OrdinalIgnoreCase)) throw new IOException();
                await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
            }
            finally { controller.Close(); }
        }
    }
}

internal sealed partial class Widget
{
    readonly AppStorage storage;
    bool cleaning, measuring;
    readonly DispatcherTimer maintenance = new(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMinutes(30) };
    bool CanMaintain => !closed && !test && !suspended && !cleaning && !restoringSnapshot;
    bool CanCleanWeb => CanMaintain && !P.Busy && !P.PlayingQQ && !qqSigningOut && qqPlayer?.SigningIn != true &&
        loginAttempt == null && refresh == null;
    async Task MaintainCache()
    {
        if (!CanMaintain || measuring) return;
        measuring = true;
        try
        {
            await Task.Run(() => { storage.CoverFiles.Trim(); events.Expire(); });
            if (!CanCleanWeb || S.CacheThresholdMB == 0) return;
            var report = await Task.Run(storage.Measure);
            if (CanCleanWeb && !report.Partial && report.ShouldClean(S.CacheThresholdMB))
            {
                cleaning = true;
                try { await storage.ClearWebCache(this); } finally { cleaning = false; }
            }
        }
        catch { if (!closed) events.Record(AppEvent.CacheCleanupFailed); }
        finally { measuring = false; }
    }
}
