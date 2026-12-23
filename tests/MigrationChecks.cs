using System;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SonnyWave;

internal static class MigrationChecks
{
    static void Check(bool pass, string text)
    {
        if (!pass) throw new Exception(text);
        Console.WriteLine("OK " + text);
    }

    static void Reject(Action operation, string text)
    {
        try { operation(); }
        catch (Exception e) when (e is IOException or JsonException or SqliteException or InvalidDataException)
        {
            Console.WriteLine("OK blocked " + text);
            return;
        }
        throw new Exception("Unexpected success " + text);
    }

    static void Execute(string path, string sql)
    {
        using var connection = LibraryDatabase.Open(path, SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static int Run(bool personal)
    {
        string root = Path.GetFullPath(Path.Combine(".check", "migration-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        try
        {
            if (personal)
            {
                var folder = Path.Combine(root, "copy");
                try { Original(folder); }
                finally { ClearPrivateCopy(folder); }
                var current = Path.Combine(root, "live-copy");
                try { CurrentDatabase(current); }
                finally { ClearPrivateCopy(current); }
                if (File.Exists(Path.Combine(AppStorage.Home, "Recovery", "before-rc.db")))
                {
                    var prior = Path.Combine(root, "v1-copy");
                    try { CurrentDatabase(prior, archived: true); }
                    finally { ClearPrivateCopy(prior); }
                }
            }
            HistoryChecks.Verify(Path.Combine(root, "history"));
            Synthetic(Path.Combine(root, "fixture"));
            SettingsSafety(Path.Combine(root, "preferences"));
            Writer(Path.Combine(root, "concurrent"));
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }

    // Only the known fixture files inside this run's unique directory can be removed.
    // Refuse unexpected links or leftovers, never traverse a user-selected directory.
    internal static void ClearPrivateCopy(string folder)
    {
        if (!Directory.Exists(folder)) return;
        if (!folder.StartsWith(Path.GetFullPath(".check") + Path.DirectorySeparatorChar + "migration-", StringComparison.OrdinalIgnoreCase) ||
            File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Untrusted test folder");
        int count = 0; long bytes = 0;
        void Clean(string directory, params string[] names)
        {
            if (!Directory.Exists(directory)) return;
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected link");
            foreach (var name in names)
            {
                var file = new FileInfo(Path.Combine(directory, name));
                if (!file.Exists) continue;
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected link");
                long size = file.Length;
                file.Delete();
                count++; bytes += size;
            }
            Directory.Delete(directory, false);
        }
        var recovery = Path.Combine(folder, "Recovery");
        if (Directory.Exists(recovery))
        {
            if (File.GetAttributes(recovery).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected link");
            foreach (var undo in new DirectoryInfo(recovery).EnumerateFiles("before-restore-*.zip"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(undo.Name)["before-restore-".Length..], "N", out _) ||
                    undo.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected restore backup");
                long size = undo.Length;
                undo.Delete();
                count++; bytes += size;
            }
        }
        Clean(recovery, "library.json", "settings.json", "library.migrated", "before-rc.library.json", "before-rc.db", "before-rc.settings.json",
            "before-1.0.0.settings.json", "before-1.0.0.settings.json.bak",
            "before-history-v2.db", "before-history-v2.settings.json", "before-history-v2.settings.json.bak", "before-history-v2.library.json");
        Clean(folder, "library.db", "library.db-journal", "library.json", "settings.json", "settings.json.bak");
        Console.WriteLine($"Private migration fixture removed: {count} files, {bytes} bytes");
    }

    static void Original(string folder)
    {
        Directory.CreateDirectory(folder);
        string legacy = Path.Combine(folder, "library.json");
        string config = Path.Combine(folder, "settings.json");
        foreach (string path in new[] { legacy, config })
        {
            string source = Path.Combine(AppStorage.Home, Path.GetFileName(path));
            if (!File.Exists(source)) throw new Exception("Original JSON needed for the optional real-data comparison.");
            File.Copy(source, path);
        }
        byte[] before = File.ReadAllBytes(legacy), prefs = File.ReadAllBytes(config);
        var sourceLibrary = JsonSerializer.Deserialize<MusicLibrary>(before)!;
        var store = new LibraryStore(folder);
        var timer = Stopwatch.StartNew();
        var library = store.Load();
        Console.WriteLine($"Migrated {library.Lists.Count} playlists, {library.Lists.Sum(x => x.Songs.Count)} items, {library.Liked.Count} favorites, {library.Recent.Count} recent in {timer.Elapsed.TotalMilliseconds:F1} ms");
        Check(store.Migrated && LibraryRows.Equivalent(sourceLibrary, library) &&
            JsonSerializer.Serialize(sourceLibrary) == JsonSerializer.Serialize(library), "all fields, order, local, liked and recent preserved");
        Check(File.ReadAllBytes(legacy).SequenceEqual(before) && File.ReadAllBytes(config).SequenceEqual(prefs) &&
            File.ReadAllBytes(Path.Combine(folder, "Recovery", "library.json")).SequenceEqual(before) &&
            File.ReadAllBytes(Path.Combine(folder, "Recovery", "settings.json")).SequenceEqual(prefs), "unchanged inputs and byte-identical recovery");
        timer.Restart();
        library = store.Load();
        Console.WriteLine($"Second open {timer.Elapsed.TotalMilliseconds:F1} ms");
        Check(!store.Migrated && LibraryRows.Equivalent(sourceLibrary, library), "idempotent reopen");
        var settings = new SettingsStore(folder);
        var saved = settings.Load();
        Check(!settings.ReadOnly && settings.Save(saved), "read and write copied settings");
        var after = JsonSerializer.SerializeToElement(new SettingsStore(folder).Load());
        using var old = JsonDocument.Parse(prefs);
        Check(old.RootElement.EnumerateObject().All(x => after.TryGetProperty(x.Name, out var current) && current.ToString() == x.Value.ToString()),
            "every original setting round-trips");
        var songs = library.Lists.SelectMany(x => x.Songs).ToList();
        if (songs.Count > 0)
        {
            library.Played(songs[^1]);
            timer.Restart();
            store.Save(library);
            Console.WriteLine($"Recent edit {timer.Elapsed.TotalMilliseconds:F1} ms / {store.WrittenRows} inserted rows");
            Check(store.WrittenRows <= 80 && LibraryRows.Equivalent(library, store.ReadOnly()), "history edit leaves playlists intact");
        }
    }
    // Explicit preflight command. Copy the live database under its read lock,
    // reconcile and verify only this copy, and leave a portable ZIP in .check.
    // Never import into or write any files to the user's live profile.
    internal static int ReleaseBackup()
    {
        string root = Path.GetFullPath(Path.Combine(".check", "migration-" + Guid.NewGuid().ToString("N")));
        string folder = Path.Combine(root,"backup-check");
        try
        {
            if (!File.Exists(Path.Combine(AppStorage.Home, "library.db"))) throw new InvalidOperationException();
            CurrentDatabase(folder, export:true);
            return 0;
        }
        catch (Exception e) { Console.WriteLine("Backup preflight failed: "+e.GetType().Name); return 1; }
        finally
        {
            ClearPrivateCopy(folder);
            if (Directory.Exists(root)) Directory.Delete(root, false);
        }
    }

    static void CurrentDatabase(string folder, bool archived = false, bool export = false)
    {
        string db = Path.Combine(AppStorage.Home, archived ? "Recovery/before-rc.db" : "library.db");
        if (!File.Exists(db)) { Console.WriteLine("No installed SQLite profile to copy"); return; }
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "Recovery"));
        using (var reader = LibraryDatabase.Open(db, SqliteOpenMode.ReadOnly))
        using (var tx = reader.BeginTransaction(deferred: true))
        using (var cmd = reader.CreateCommand())
        {
            // Hold the shared read lock over the copy so a normal save cannot tear pages.
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT generation FROM state";
            _ = cmd.ExecuteScalar();
            File.Copy(db, Path.Combine(folder, "library.db"));
        }
        foreach (string name in new[] { "library.json", "settings.json", "settings.json.bak", "Recovery/library.migrated", "Recovery/library.json", "Recovery/before-rc.library.json" })
        {
            if (archived && name is "settings.json.bak" or "Recovery/before-rc.library.json") continue;
            string path = Path.Combine(AppStorage.Home, archived && name == "settings.json" ? "Recovery/before-rc.settings.json" : name);
            if (File.Exists(path)) File.Copy(path, Path.Combine(folder, name));
        }
        var store = new LibraryStore(folder);
        var before = LibraryDatabase.Read(store.Database, true);
        var original = File.ReadAllBytes(store.Database);
        var cfg = File.ReadAllBytes(Path.Combine(folder, "settings.json"));
        var timer = Stopwatch.StartNew();
        var migrated = store.Load();
        Console.WriteLine($"SQLite v{before.Version} -> v2 in {timer.ElapsedMilliseconds} ms on isolated copy");
        if (export)
        {
            var storePrefs = new SettingsStore(folder);
            var value = storePrefs.Load();
            Check(!storePrefs.ReadOnly,"readable primary preferences");
            bool recovered = storePrefs.RecoverQueuePosition(value,migrated.Queue);
            var saved = SettingsStore.Export(value);
            var target = Path.GetFullPath(Path.Combine(".check","release-backup.zip"));
            BackupArchive.Write(target,migrated,saved);
            var checkedCopy = BackupArchive.Read(target);
            Check(LibraryRows.Equivalent(checkedCopy.Library,migrated) &&
                SettingsStore.Export(checkedCopy.Preferences).SequenceEqual(saved) &&
                checkedCopy.Library.Queue.SequenceEqual(migrated.Queue),"portable export validated with the actual import reader");
            Console.WriteLine($"OK copied lists={migrated.Lists.Count} largest={migrated.Lists.Select(x=>x.Songs.Count).DefaultIfEmpty().Max()} queue={migrated.Queue.Count} verifiedPosition={recovered} reconciled={store.Reconciled}");
            return;
        }
        var expected = before.Library.Copy();
        if (store.Reconciled)
        {
            var legacy = LibraryStore.Parse(File.ReadAllBytes(Path.Combine(folder, "library.json")));
            if (before.Version == 2 && migrated.Recent.Count == MusicLibrary.RecentLimit &&
                !migrated.Recent.SequenceEqual(legacy.Recent))
            {
                var retained = before.Library.Recent.Concat(legacy.Recent.Where(song =>
                    !before.Library.Recent.Any(entry => entry.Same(song) || entry == (song with { Art = entry.Art }))))
                    .Take(MusicLibrary.RecentLimit);
                Check(migrated.Recent.SequenceEqual(retained), "full recent window preserves current order and only fills free slots");
            }
            else Check(legacy.Recent.All(t => migrated.Recent.Any(x => x.Same(t))) && before.Library.Recent.All(t =>
                migrated.Recent.Any(x => x.Same(t))), $"history union includes both copies, {migrated.Recent.Count} recent");
            string name = before.Version == 1 ? "before-rc" : "before-history-v2";
            Check(File.ReadAllBytes(Path.Combine(folder, "Recovery", name + ".library.json")).SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "library.json"))),
                "alternative JSON preserved");
            Check(File.ReadAllBytes(Path.Combine(folder, "Recovery", name + ".db")).SequenceEqual(original) &&
                File.ReadAllBytes(Path.Combine(folder, "Recovery", name + ".settings.json")).SequenceEqual(cfg) &&
                File.ReadAllBytes(Path.Combine(folder, "settings.json")).SequenceEqual(cfg), "pre-merge database and settings preserved byte for byte");
            if (before.Version == 2 && File.Exists(Path.Combine(folder, "settings.json.bak")))
            {
                var saved = new SettingsStore(folder);
                var value = saved.Load();
                var currentBackup = File.ReadAllBytes(Path.Combine(folder, "settings.json.bak"));
                Check(File.ReadAllBytes(Path.Combine(folder, "Recovery", name + ".settings.json.bak")).SequenceEqual(currentBackup),
                    "full configuration backup kept on a divergent profile");
                if (saved.RecoverQueuePosition(value, migrated.Queue))
                    Check(value.QueueIndex == SettingsStore.Parse(currentBackup).QueueIndex &&
                        value.QueueTime == SettingsStore.Parse(currentBackup).QueueTime &&
                        value.RememberNetEase == SettingsStore.Parse(cfg).RememberNetEase,
                        "recovered last verified queue slot without changing login preference");
            }
            expected.Recent = migrated.Recent.ToList();
        }
        Check(LibraryRows.Equivalent(migrated, expected) && LibraryRows.Equivalent(new LibraryStore(folder).Load(), migrated) &&
            migrated.Lists.Any(x => x.Songs.Count == 3564), "installed SQLite copy round-trips all 3564 items and preferences");
        if (before.Version == 1)
            Check(File.ReadAllBytes(Path.Combine(folder, "Recovery", "before-rc.db")).SequenceEqual(original) &&
                File.ReadAllBytes(Path.Combine(folder, "Recovery", "before-rc.settings.json")).SequenceEqual(cfg) &&
                File.ReadAllBytes(Path.Combine(folder, "settings.json")).SequenceEqual(cfg), "byte identical pre-RC database and settings backup");
        var edit = new LibraryStore(folder);
        var changed = edit.Load();
        var list = changed.Lists.First(x => x.Songs.Count == 3564);
        // Once RC1 has run, the isolated copy may already contain a queue.
        // Verify its order and duplicate slots before testing a fresh insert.
        if (changed.Queue.Count > 0)
        {
            Check(changed.Queue.SequenceEqual(before.Library.Queue), "installed queue survives re-opening the copy");
            changed.Queue = [];
            edit.Save(changed);
            Check(edit.ReadOnly().Queue.Count == 0, "queue fixture cleared on isolated copy only");
        }
        var generationBeforeQueue = LibraryDatabase.Read(edit.Database, true).Generation;
        changed.Queue = list.Songs.ToList();
        edit.Save(changed);
        Check(edit.WrittenRows == 3564 && LibraryDatabase.Read(edit.Database, true).Generation == generationBeforeQueue + 1 && LibraryRows.Equivalent(changed, edit.ReadOnly()), "persistent queue preserves duplicates and order");
        using (var c = LibraryDatabase.Open(edit.Database, SqliteOpenMode.ReadOnly))
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT COUNT(*) FROM tracks";
            var count = Convert.ToInt64(q.ExecuteScalar());
            q.CommandText = "SELECT COUNT(*) FROM entries";
            Check(Convert.ToInt64(q.ExecuteScalar()) >= count + 3564, "canonical metadata shared across lists and queue");
        }
        changed.Queue[2] = changed.Queue[2] with { File = "mock.wav", AddedAt = 100 };
        edit.Save(changed);
        Check(edit.WrittenRows == 1 && LibraryRows.Equivalent(changed, edit.ReadOnly()), "one occurrence edit writes exactly one entry");
    }

    static void Synthetic(string folder)
    {
        Directory.CreateDirectory(folder);
        var example = new Song("曲目 🎧", "甲 / 乙", "A", "1", "X:\\未挂载\\文件.flac", "art", null, true);
        var other = example with { File = null, Online = false };
        var mix = new MixList(MusicServices.Net, "1", "清单", 5, [example, other, example]);
        var fixture = new MusicLibrary
        {
            Local = [example with { Cloud = false }],
            Lists = [mix, new(MusicServices.QQ, "1", "QQ", 1, [other with { Cloud = false }])],
            Liked = [example, other, example with { Online = true }], Recent = [other, example]
        };
        var legacy = fixture.Copy();
        legacy.Recent.Insert(0, example with { Id = "2" });
        Check(LibraryStore.ReconcileLegacy(fixture, legacy, fixture).Recent.Count == 3, "legacy additive history accepted");
        var incorrect = legacy.Copy();
        incorrect.Lists[0] = mix with { Songs = [other, example, example] };
        Reject(() => LibraryStore.ReconcileLegacy(fixture, incorrect, fixture), "catalog reorder during history merge");
        incorrect = legacy.Copy(); incorrect.Liked.Clear();
        Reject(() => LibraryStore.ReconcileLegacy(fixture, incorrect, fixture), "favorite conflict during history merge");
        var file = Path.Combine(folder, "library.json");
        File.WriteAllText(file, "{");
        var store = new LibraryStore(folder);
        Reject(() => store.Load(), "truncated JSON");
        Check(!File.Exists(store.Database) && File.ReadAllText(file) == "{", "failed migration leaves source");
        File.WriteAllText(file, JsonSerializer.Serialize(fixture));
        var original = store.Load();
        Check(LibraryRows.Equivalent(fixture, original), "duplicates, missing files, Unicode, partial list, two services and tri-state access");
        var stale = new LibraryStore(folder);
        stale.Load();
        var next = original.Copy();
        next.Lists.Reverse();
        store.Save(next);
        Check(store.WrittenRows == 0 && LibraryRows.Equivalent(next, store.ReadOnly()), "playlist reorder does not rewrite tracks");
        Reject(() => stale.Save(original), "concurrent stale writer");

        Execute(store.Database, "CREATE TRIGGER fail_insert BEFORE INSERT ON entries BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END");
        var broken = next.Copy();
        broken.Lists.Clear();
        broken.Liked.Add(example);
        Reject(() => store.Save(broken), "failure after removals");
        Check(LibraryRows.Equivalent(next, store.ReadOnly()), "transaction rolled back every change");
        Execute(store.Database, "DROP TRIGGER fail_insert");
        store.Save(broken);
        Check(LibraryRows.Equivalent(broken, store.ReadOnly()), "retry succeeds after rollback");
        var src = File.ReadAllBytes(file);
        File.AppendAllText(file, " ");
        Reject(() => new LibraryStore(folder).Load(), "older app changed legacy JSON");
        File.WriteAllBytes(file, src);
        Execute(store.Database, "PRAGMA user_version=99");
        Reject(() => new LibraryStore(folder).Load(), "future database version");
        Reject(() => store.Save(next), "schema changed between open and save");
        Check(LibraryRows.Equivalent(new LibraryStore(folder).Fallback(), fixture), "read-only fallback retains source");
        File.Move(store.Database, store.Database + ".held");
        Reject(() => new LibraryStore(folder).Load(), "previously migrated database missing");
        File.WriteAllText(store.Database, "broken");
        Reject(() => new LibraryStore(folder).Load(), "corrupt database");
        Check(File.ReadAllText(store.Database) == "broken", "corrupt file not overwritten");
        File.WriteAllText(file, "{");
        Check(LibraryRows.Equivalent(store.Fallback(), fixture), "verified recovery used when both working files are corrupt");
    }

    internal static async Task Workspace(Widget unused)
    {
        string root = Path.GetFullPath(Path.Combine(".check", "workspace-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        string config = Path.Combine(root, "settings.json");
        var original = """{"Dark":true,"Desktop":false,"Volume":0.37,"AutoConnect":false,"UserOption":{"test":42},"CacheThresholdMB":64}""";
        File.WriteAllText(config, original);
        File.WriteAllText(Path.Combine(root, "library.json"), """{"Lists":[],"Liked":[],"Recent":[],"Local":[]}""");
        var source = new MixList(MusicServices.Net, "789", "Fixture", 3564,
            Enumerable.Range(1, 3564).Select(i => new Song("🎶 " + i, "artist", "album", i.ToString(), Cloud: true, Online: true)).ToList());
        var store = new LibraryStore(root);
        var w = new Widget(true, root);
        try
        {
            var s = w.F.Shelf;
            Check(w.F.Dark && !w.S.AutoConnect && !w.S.Desktop && w.S.CacheThresholdMB == 64, "widget initial settings from JSON");
            await w.CommitPlaylists([ImportReview.Compare(source, s.Library)]);
            Check(s.Count == source.Total && s.Open && s.Net && store.ReadOnly().Lists.Single().Songs.SequenceEqual(source.Songs),
                "background database import updates the five-row view");
            Execute(store.Database, "CREATE TRIGGER no_write BEFORE INSERT ON entries BEGIN SELECT RAISE(ABORT, 'fault'); END");
            await w.LibraryClick(101);
            Check(s.Library.Liked.Count == 0 && s.Status.Length > 0 && s.Count == source.Total && store.ReadOnly().Liked.Count == 0,
                "failed favorite is not published to UI or database");
            Execute(store.Database, "DROP TRIGGER no_write");
            await Task.WhenAll(w.LibraryClick(101), w.LibraryClick(105));
            Check(s.Library.Liked.Select(x => x.Id).SequenceEqual(new[] { "3", "1" }), "adjacent favorites use sequential transactions");
            w.Switch();
            w.SelectMode(true);
            w.ConfigureLink(false, true);
            w.S.PreferredPlayer = MusicApp.QQ;
            w.Save();
            string backup = Path.Combine(root, "verified.zip");
            await w.Backup(backup);
            var saved = File.ReadAllBytes(backup);
            try { await w.Backup(backup); throw new Exception("overwrote archive"); } catch (IOException) { }
            Check(File.ReadAllBytes(backup).SequenceEqual(saved), "duplicate export does not overwrite backup");
            using (var zip = ZipFile.OpenRead(backup))
                Check(zip.Entries.Count == 2 && zip.GetEntry("library.json") != null && zip.GetEntry("settings.json") != null, "archive contains only library and preferences");
            string restore = Path.Combine(root, "restored");
            ZipFile.ExtractToDirectory(backup, restore);
            var fromBackup = new LibraryStore(restore).Load();
            var fromPrefs = new SettingsStore(restore).Load();
            Check(LibraryRows.Equivalent(s.Library, fromBackup) && fromPrefs.PreferredPlayer == MusicApp.QQ &&
                fromPrefs.Cd && fromPrefs.Linked && fromPrefs.Additional == null, "portable backup imports into empty profile with new likes and link settings");
        }
        finally { w.Close(); }
        w = new Widget(true, root);
        try
        {
            var s = w.F.Shelf;
            Check(w.S.Cd && w.S.Dark && w.S.Linked && w.S.LockPlayer && w.S.PreferredPlayer == MusicApp.QQ &&
                Math.Abs(w.P.Volume - .37) < .001 && File.ReadAllText(config).Contains("UserOption"), "widget restart retains theme, disc, volume, lock and unknown fields");
            Check(s.Library.Lists.Single().Songs.SequenceEqual(source.Songs) && s.Library.Liked.Count == 2, "restart retains full library");
            s.Select(0, s.Library.Lists.Single());
            await w.LibraryClick(17);
            Check(s.Library.Lists.Count == 1 && s.Confirm, "first delete click only arms confirmation");
            await w.LibraryClick(17);
            Check(s.Library.Lists.Count == 0 && store.ReadOnly().Liked.Count == 2, "confirmed removal retains favorites");
        }
        finally { w.Close(); }
        Check(File.ReadAllText(Path.Combine(root, "Recovery", "settings.json")) == original, "initial recovery copy unchanged after multiple launches");
        var before = File.ReadAllBytes(config);
        Execute(store.Database, "PRAGMA user_version=91");
        w = new Widget(true, root);
        try
        {
            w.Switch();
            try { await w.CommitPlaylists([ImportReview.Compare(source, w.F.Shelf.Library)]); throw new Exception("wrote incompatible format"); }
            catch (IOException) { }
        }
        finally { w.Close(); }
        Check(File.ReadAllBytes(config).SequenceEqual(before), "read-only rescue does not overwrite settings at exit");
    }

    internal static async Task Recovery(Widget unused)
    {
        string root = Path.GetFullPath(Path.Combine(".check", "recovery-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var first = new Song("summer", "artist", "album", "777", Online: true, Cloud: true);
        var second = first with { Id = "123" };
        var data = new MusicLibrary { Lists = [new(MusicServices.Net, "815", "radio", 2, [first, second])],
            Queue = [second, first], Liked = [second], Recent = [first] };
        var state = new Settings { QueueIndex = 1, Volume = .34, Dark = true, Cd = true, ShowAccountInfo = true };
        var archive = Path.Combine(root, "import.zip");
        BackupArchive.Write(archive, data, SettingsStore.Export(state));
        var snapshot = BackupArchive.Read(archive);
        Check(LibraryRows.Equivalent(snapshot.Library, data) && snapshot.Preferences.QueueIndex == 1, "read ZIP with queue and settings");
        var w = new Widget(true, root);
        try
        {
            await w.RestoreBackup(snapshot);
            Check(LibraryRows.Equivalent(data, w.F.Shelf.Library) && w.P.CurrentCloud == first && !w.P.Playing &&
                !w.S.ShowAccountInfo && w.F.Cd && w.F.Dark && Math.Abs(w.P.Volume - .34) < .001, "live recovery keeps private account policy and stays paused");
            var safe = Directory.GetFiles(Path.Combine(root, "Recovery"), "before-restore-*.zip").Single();
            Check(BackupArchive.Read(safe).Library.Lists.Count == 0, "verified undo backup saved before replacement");
            w.ResetPreferences();
            Check(!w.F.Cd && !w.F.Dark && w.S.Desktop && w.S.Layout == PlayerLayout.Full &&
                LibraryRows.Equivalent(w.F.Shelf.Library, data), "reset leaves favorites, history and queue intact");
        }
        finally { w.Close(); }
        w = new Widget(true, root);
        try
        {
            await w.Initialize();
            Check(LibraryRows.Equivalent(w.F.Shelf.Library, data) && w.P.CurrentCloud == first && !w.P.Playing, "restored queue still correct after restart");
        }
        finally { w.Close(); }
        var blocker = Path.Combine(root, "blocked.zip");
        File.Copy(archive, blocker);
        using (var zip = ZipFile.Open(blocker, ZipArchiveMode.Update)) zip.CreateEntry("../do-not-extract");
        Reject(() => BackupArchive.Read(blocker), "unexpected ZIP entry");
        var malicious = data.Copy(); malicious.Local.Add(first with { File = @"C:\fixture.exe" });
        var unsupported = Path.Combine(root, "unsupported.zip");
        BackupArchive.Write(unsupported, malicious, SettingsStore.Export(state));
        Reject(() => BackupArchive.Read(unsupported), "non-audio backup paths");

        var log = new EventLog(root);
        log.Record(AppEvent.AppStarted);
        Check(log.Interrupted(), "detect missing clean exit");
        File.AppendAllText(Path.Combine(root, "events.log"), "2000-01-01T12:00:00Z invalid sample value\n");
        var text = Path.Combine(root, "diagnostic.txt");
        log.Export(text);
        var report = File.ReadAllText(text);
        Check(report.Contains("AppStarted") && !report.Contains("invalid") && !report.Contains(root) &&
            !report.Contains(first.Title), "diagnostics revalidate and omit unknown text and personal data");
        log.Record(AppEvent.AppClosed);
        Check(!log.Interrupted(), "normal exit recognized");
        Reject(() => log.Export(text), "overwriting existing diagnostic destination");
    }

    static void Writer(string folder)
    {
        var store = new LibraryStore(folder);
        var writer = new LibraryWriter(store, store.Load());
        var edits = Enumerable.Range(1, 100).Select(i => writer.Edit(copy =>
        {
            var item = new Song("fixture", "", "", i.ToString(), Cloud: true);
            copy.Played(item);
            if (i % 10 == 0) copy.Liked.Add(item);
            if (i == 50) throw new InvalidDataException();
        })).ToArray();
        writer.Finish().GetAwaiter().GetResult();
        var persisted = store.ReadOnly();
        Check(edits.Count(x => x.IsFaulted) == 1 && edits[49].Exception!.InnerException is InvalidDataException &&
            persisted.Recent.Count == 80 && persisted.Recent[0].Id == "100" && persisted.Recent.All(x => x.Id != "50") &&
            persisted.Liked.Count == 9, "100 overlapping edits, failed item isolated, bounded history, shutdown flush");
        var log = new EventLog(folder);
        string logFile = Path.Combine(folder, "events.log");
        File.WriteAllText(logFile, new string(' ', EventLog.Limit));
        log.Record(AppEvent.LibraryMigrated);
        log.Record((AppEvent)10000);
        var report = new AppStorage(folder).Measure();
        Check(File.ReadAllLines(logFile).Length == 1 && File.ReadAllText(logFile).EndsWith(" LibraryMigrated\n") &&
            report.Diagnostics > EventLog.Limit && report.Diagnostics <= EventLog.Limit * 2 && report.Library > 0 &&
            report.Total == report.Diagnostics + report.Backups + report.Library, "bounded, typed local diagnostics and complete storage accounting");
    }

    static void SettingsSafety(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "settings.json");
        File.WriteAllText(file, """{"Zoom":0.85,"Linked":true,"NewOption":{"preserve":42},"Muted":true,"Files":["fixture.wav"]}""");
        var store = new SettingsStore(folder);
        var value = store.Load();
        value.Volume = .35;
        Check(store.Save(value) && File.ReadAllText(file).Contains("preserve"), "unknown settings retained");
        File.WriteAllText(file, "{");
        Check(!store.Save(new Settings()) && store.ReadOnly, "external edit detected");
        store = new SettingsStore(folder);
        value = store.Load();
        Check(store.ReadOnly && value.Linked && value.Muted && !store.Save(value) && File.ReadAllText(file) == "{",
            "settings backup recovery without overwriting damage");
    }
}
