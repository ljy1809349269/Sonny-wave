using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SonnyWave;
using EventLog = SonnyWave.EventLog;

internal static class RestartChecks
{
    static string Dir(Guid id) => Path.GetFullPath(Path.Combine(".check", "restart-" + id.ToString("N")));
    const int Interrupted = 73;

    // Child process only. It will never accept a user-supplied file name or
    // enter a pre-existing profile. The process stops before the last COMMIT.
    internal static int InterruptFixture(Guid marker)
    {
        string path = Dir(marker);
        if (Directory.Exists(path)) return 5;
        Directory.CreateDirectory(path);
        var log = new EventLog(path);
        log.Record(AppEvent.AppStarted);
        var store = new LibraryStore(path);
        var value = store.Load();
        var songs = Enumerable.Range(1, 3564).Select(i =>
            new Song("quiet " + i, "fixture", "demo", i.ToString(), Online: true, Cloud: true)).ToList();
        value.Lists = [new(MusicServices.Net, "999", "Fixture", songs.Count, songs)];
        value.Queue = [songs[8], songs[2], songs[8]];
        value.Liked = [songs[53]];
        store.Save(value);
        var settings = new SettingsStore(path);
        settings.Load();
        if (!settings.Save(new Settings { QueueIndex = 2, QueueTime = 42.5, Muted = true, Cd = true })) return 6;
        using var db = LibraryDatabase.Open(store.Database, SqliteOpenMode.ReadWrite);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA cache_size=3; PRAGMA cache_spill=ON;";
        cmd.ExecuteNonQuery();
        using var txn = db.BeginTransaction();
        cmd.Transaction = txn;
        cmd.CommandText = "UPDATE entries SET added=333";
        if (cmd.ExecuteNonQuery() < songs.Count) return 7;
        Environment.Exit(Interrupted);
        return 8;
    }

    internal static async Task Reopen(Widget unused)
    {
        Guid id = Guid.NewGuid();
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(RestartChecks).Assembly.Location);
        start.ArgumentList.Add("--restart-probe");
        start.ArgumentList.Add(id.ToString("N"));
        using var child = Process.Start(start) ?? throw new InvalidOperationException("no child");
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } throw; }
        if (child.ExitCode != Interrupted) throw new InvalidOperationException("missing interrupt " + child.ExitCode);
        string root = Dir(id);
        var journal = new FileInfo(Path.Combine(root, "library.db-journal"));
        var log = new EventLog(root);
        if (!journal.Exists || journal.Length == 0 || !log.Interrupted()) throw new IOException("fixture journal missing");
        Console.WriteLine($"OK process ended mid-transaction, journal={journal.Length}, unclean launch detected");
        var w = new Widget(true, root);
        try
        {
            await w.Initialize();
            var lib = w.F.Shelf.Library;
            if (lib.Lists.Single().Songs.Count != 3564 || lib.Lists[0].Songs.Any(x => x.AddedAt != 0) ||
                lib.Liked.Single().Id != "54" || lib.Queue.Count != 3 || w.P.QueuePosition != 2 ||
                w.P.CurrentCloud?.Id != "9" || w.P.Seconds != 42.5 || w.P.Playing || !w.P.Muted || !w.F.Cd)
                throw new InvalidDataException("recovery lost data or started audio");
            w.AddToQueue(lib.Liked.Single(), true);
        }
        finally { w.Close(); }
        var restored = new LibraryStore(root).ReadOnly();
        if (restored.Queue.Count != 4 || restored.Queue[3].Id != "54") throw new IOException("recovered library read only");
        log.Record(AppEvent.AppClosed);
        if (log.Interrupted()) throw new IOException("clean shutdown missing");
        Console.WriteLine("OK rollback, 3564 entries, likes, queue duplicate, time, muted pause and durable post-restart edits");
    }
}
