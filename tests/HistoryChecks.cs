using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SonnyWave;

internal static class HistoryChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("OK " + label);
    }

    internal static void Verify(string root)
    {
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "library.json");
        var first = new Song("First", "Fixture", "", "1", Cloud: true, Online: true);
        var second = first with { Title = "Second", Id = "2" };
        var third = first with { Title = "Third", Id = "3" };
        var legacy = new MusicLibrary
        {
            Lists = [new(MusicServices.Net, "001", "Test", 3, [first, second, third])], Recent = [first]
        };
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(legacy));
        var store = new LibraryStore(root);
        var current = store.Load();
        current.Played(second);
        current.Queue = [first, third, first, second];
        current.Liked.Add(first);
        var added = new Song("Added", "Fixture", "", "0012NewSong003");
        current.Lists.Insert(0, new MixList(MusicServices.QQ, "001", "New", 1, [added]));
        current.Lists.Add(new MixList(MusicServices.Net, "002", "Another", 1, [third]));
        store.Save(current);
        var old = LibraryDatabase.Read(store.Database, true);
        var original = File.ReadAllBytes(store.Database);
        var cfg = Path.Combine(root, "settings.json");
        var data = SettingsStore.Export(new Settings { QueueIndex = 2, QueueTime = 15 });
        File.WriteAllBytes(cfg, data);
        void Block(MusicLibrary conflict, string label)
        {
            File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(conflict));
            try { new LibraryStore(root).Load(); throw new Exception("accepted " + label); }
            catch (InvalidDataException) { }
            Check(File.ReadAllBytes(store.Database).SequenceEqual(original) &&
                File.ReadAllBytes(cfg).SequenceEqual(data), "history conflict preserves files: " + label);
        }

        legacy.Played(third);
        void RejectCurrent(MusicLibrary candidate, string label)
        {
            var baseline = LibraryStore.Parse(File.ReadAllBytes(Path.Combine(root, "Recovery", "library.json")));
            try { LibraryStore.ReconcileLegacy(baseline, legacy, candidate, true); throw new Exception("accepted " + label); }
            catch (InvalidDataException) { }
            Check(File.ReadAllBytes(store.Database).SequenceEqual(original), "current playlist conflict preserves database: " + label);
        }
        var altered = current.Copy();
        altered.Lists.Insert(0, current.Lists[1]);
        RejectCurrent(altered, "duplicate original ID");
        altered = current.Copy();
        altered.Lists.RemoveAt(1);
        RejectCurrent(altered, "missing original playlist");
        altered = current.Copy();
        altered.Lists[1] = altered.Lists[1] with { Songs = [third, first, second] };
        RejectCurrent(altered, "original song order changed");
        var bad = legacy.Copy();
        bad.Queue = [second];
        Block(bad, "legacy queue");
        bad = legacy.Copy();
        bad.Lists[0] = bad.Lists[0] with { Songs = [second, first, third] };
        Block(bad, "catalog order");
        bad = legacy.Copy(); bad.Liked.Add(third);
        Block(bad, "legacy favorite");
        bad = legacy.Copy(); bad.Recent.Clear(); bad.Recent.Add(third);
        Block(bad, "history deletion");
        bad = legacy.Copy(); bad.Played(first with { File = "unknown.wav", Id = "4" });
        Block(bad, "outside catalog");
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(legacy));
        var captured = File.ReadAllBytes(file);
        var next = new LibraryStore(root);
        var combined = next.Load();
        var after = LibraryDatabase.Read(store.Database, true);
        var expected = current.Copy(); expected.Recent.Add(third);
        Check(next.Reconciled && !next.Migrated && after.Generation == old.Generation + 1 &&
            after.Digest == SafeFiles.Digest(captured) && LibraryRows.Equivalent(combined, expected),
            "v2 history union keeps newly imported QQ and NetEase playlists, favorites and duplicate queue positions");
        var recovery = Path.Combine(root, "Recovery", "before-history-v2");
        Check(File.ReadAllBytes(recovery + ".db").SequenceEqual(original) &&
            File.ReadAllBytes(recovery + ".library.json").SequenceEqual(captured) &&
            File.ReadAllBytes(recovery + ".settings.json").SequenceEqual(data) &&
            File.ReadAllBytes(file).SequenceEqual(captured) && File.ReadAllBytes(cfg).SequenceEqual(data),
            "v2 reconciliation preserves three byte-identical recovery files");
        Check(LibraryRows.Equivalent(new LibraryStore(root).Load(), expected) &&
            LibraryDatabase.Read(store.Database, true).Generation == after.Generation,
            "v2 history merge happens once");
        Check(new AppStorage(root).Measure().Backups >= original.Length + captured.Length + data.Length,
            "history backups are counted outside clearable cache");

        CheckResume(Path.Combine(root, "slots"), current);
        var folder = Path.Combine(root, "rollback");
        Directory.CreateDirectory(folder);
        string other = Path.Combine(folder, "library.json");
        legacy.Recent.RemoveAt(0);
        File.WriteAllBytes(other, JsonSerializer.SerializeToUtf8Bytes(legacy));
        store = new LibraryStore(folder);
        store.Load(); store.Save(current);
        using (var db = LibraryDatabase.Open(store.Database, SqliteOpenMode.ReadWrite))
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "CREATE TRIGGER block_insert BEFORE INSERT ON entries BEGIN SELECT RAISE(ABORT, 'fixture'); END";
            cmd.ExecuteNonQuery();
        }
        var prior = LibraryDatabase.Read(store.Database, true);
        legacy.Played(third);
        File.WriteAllBytes(other, JsonSerializer.SerializeToUtf8Bytes(legacy));
        try { new LibraryStore(folder).Load(); throw new Exception("write fault not detected"); }
        catch (SqliteException) { }
        var kept = LibraryDatabase.Read(store.Database, true);
        Check(kept.Digest == prior.Digest && prior.Generation == kept.Generation &&
            LibraryRows.Equivalent(kept.Library, prior.Library), "failed history merge rolls back rows, fingerprint and generation");
    }

    static void CheckResume(string root, MusicLibrary queue)
    {
        string file = Path.Combine(root, "settings.json");
        string prefix = Path.Combine(root, "Recovery", "before-history-v2.settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
        var rich = new Settings { CloudSong = queue.Queue[2].Id, QueueIndex = 2, QueueTime = 19, Volume = .75,
            RememberNetEase = true, AutoSync = true, Linked = true, ShowAccountInfo = true };
        var newer = SettingsStore.Export(rich);
        var primary = """{"Volume":0.25,"RememberNetEase":false,"Linked":false}""";
        File.WriteAllText(file, primary);
        File.WriteAllText(prefix, primary);
        File.WriteAllBytes(prefix + ".bak", newer);
        File.WriteAllBytes(file + ".bak", newer);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        var store = new SettingsStore(root);
        var prefs = store.Load();
        var changed = queue.Queue.ToList();
        changed.RemoveAt(1);
        Check(!store.RecoverQueuePosition(prefs, changed) && prefs.QueueIndex == 0, "ignore a backup pointing at a different occurrence");
        Check(store.RecoverQueuePosition(prefs, queue.Queue) && prefs.QueueIndex == 2 && prefs.QueueTime == 19 &&
            !prefs.RememberNetEase && !prefs.Linked && !prefs.AutoSync && !prefs.ShowAccountInfo && prefs.Volume == .25,
            "only missing resume fields recovered, with no settings or permissions imported");
        File.WriteAllBytes(file + ".bak", SettingsStore.Export(new Settings()));
        Check(!store.RecoverQueuePosition(store.Load(), queue.Queue), "changed backup ignored");
        File.WriteAllBytes(file + ".bak", newer);
        File.SetLastWriteTimeUtc(file + ".bak", DateTime.UtcNow.AddHours(-2));
        Check(!store.RecoverQueuePosition(store.Load(), queue.Queue), "older backup ignored");
        primary = """{"QueueIndex":0,"QueueTime":0}""";
        File.WriteAllText(file, primary); File.WriteAllText(prefix, primary);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
        Check(!store.RecoverQueuePosition(store.Load(), queue.Queue),
            "never replace an explicit first slot or zero position");
    }
}
