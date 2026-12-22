using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SonnyWave;

internal static partial class ReleaseGates
{
    // Opt-in, offline verification of the pre-upgrade export. No song name,
    // account state, local audio path or web request is sent to the test log.
    internal static async Task RestorePrivateCopy(Widget ignored)
    {
        var backup = Path.Combine(AppStorage.Home,"Recovery","before-1.0.0.zip");
        var copy = BackupArchive.Read(backup);
        var index = copy.Preferences.QueueIndex;
        var position = copy.Preferences.QueueTime;
        Require(!copy.Preferences.Linked && copy.Library.Queue.Count>0, "independent queue fixture required");
        var root = Path.GetFullPath(Path.Combine(".check","migration-"+Guid.NewGuid().ToString("N")));
        var provider = new SwitchableProvider();
        try
        {
            var target = new Widget(true,root,provider);
            try
            {
                await target.RestoreBackup(copy);
                Require(!target.IsVisible && !target.P.Playing && LibraryRows.Equivalent(copy.Library,target.F.Shelf.Library),
                    "restore changed data or started playback");
            }
            finally { target.Close(); }
            var reopened = new Widget(true,root,provider);
            try
            {
                await reopened.Initialize();
                int actual = reopened.P.Deferred?.Index ?? reopened.P.Queue?.SourceIndex ?? -1;
                double at = reopened.P.Deferred?.Seconds ?? reopened.P.Seconds;
                Require(!reopened.IsVisible && !reopened.P.Playing && provider.Requests==0 &&
                    actual==index && Math.Abs(at-position)<.01 && LibraryRows.Equivalent(copy.Library,reopened.F.Shelf.Library),
                    "restart lost selection, data or progress");
                Console.WriteLine("OK portable ZIP restored and reopened on isolated SQLite, identical content, order, selected slot, time and no playback");
            }
            finally { reopened.Close(); }
        }
        finally { MigrationChecks.ClearPrivateCopy(root); }
    }

    static void Recovery(Widget w)
    {
        var host = new DesktopRecovery();
        var first = new IntPtr(15);
        var second = new IntPtr(16);
        long when = 9000;
        Require(!host.Ready(IntPtr.Zero, when) && host.Ready(first, when), "desktop candidate");
        for (int i = 0; i < 24; i++)
        {
            host.Failed(first, when);
            int delay = Math.Min(60000, 2000 << Math.Min(i,5));
            Require(!host.Ready(first, when + delay - 1) && host.Ready(first, when + delay) &&
                host.Ready(second, when), "desktop retry backoff");
            when += delay;
        }
        host.Reset();
        Require(host.Ready(first, when), "desktop resume probe");
        w.S.Desktop = true;
        w.CheckHost();
        Require(!w.IsVisible && w.DesktopHandle == IntPtr.Zero,"detached shell recovery attached to desktop");
        Console.WriteLine("OK desktop recovery with 24 rejected hosts, immediate replacement and detached wake");

        string root = Path.GetFullPath(Path.Combine(".check","rc-recovery-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        string primary = Path.Combine(root,"settings.json");
        const string old = """{"Cd":true,"Volume":0.42,"Zoom":0.88,"Files":[],"RememberNetEase":false,"SnapEdges":true,"MyOption":167}""";
        var rich = new Settings { Linked=true, RememberQQ=true, RememberNetEase=true, AutoSync=true, DiagnosticsEnabled=true,
            ShowAccountInfo=true, Motion=MotionQuality.Economy, Layout=PlayerLayout.HoverVinyl, GlassOpacity=.7, Volume=.9,
            Muted=true, SnapEdges=false, CloudSong="9", QueueIndex=1, QueueTime=13.25 };
        var data = SettingsStore.Export(rich);
        File.WriteAllText(primary,old);
        File.SetLastWriteTimeUtc(primary,DateTime.UtcNow.AddDays(-4));
        File.WriteAllBytes(primary+".bak",data);
        var store = new SettingsStore(root);
        var prefs = store.Load();
        Require(prefs.Cd && prefs.Volume==.42 && prefs.SnapEdges && prefs.Layout==PlayerLayout.Full &&
            prefs.GlassOpacity==.7 && prefs.Motion==MotionQuality.Economy && prefs.Muted &&
            !prefs.DiagnosticsEnabled && !prefs.RememberQQ && !prefs.RememberNetEase && !prefs.Linked &&
            !prefs.AutoSync && !prefs.ShowAccountInfo && prefs.Additional?["MyOption"].GetInt32()==167,
            "legacy preference precedence or privacy");
        var song = new Song("fixture","","","9",Cloud:true);
        Require(!store.RecoverQueuePosition(prefs,[song,song with { Id="99" }]), "different slot resumed");
        Require(store.RecoverQueuePosition(prefs,[song,song]) && prefs.QueueTime==13.25 && prefs.QueueIndex==1,
            "verified duplicate queue slot lost");
        Require(store.Save(prefs),"merged settings did not save");
        var prefix = Path.Combine(root,"Recovery","before-1.0.0.settings.json");
        Require(File.ReadAllText(prefix)==old && File.ReadAllBytes(prefix+".bak").SequenceEqual(data) &&
            new SettingsStore(root).Load().QueueTime==13.25, "original pair must survive the first save");
        var different = Path.Combine(root,"conflict");
        Directory.CreateDirectory(different);
        string conflict = Path.Combine(different,"settings.json");
        File.Copy(prefix, conflict);
        File.SetLastWriteTimeUtc(conflict,DateTime.UtcNow.AddDays(-2));
        File.Copy(prefix+".bak",conflict+".bak");
        var competing = new SettingsStore(different);
        var result = competing.Load();
        File.WriteAllText(conflict+".bak","{}");
        Require(!competing.Save(result) && competing.ReadOnly && File.ReadAllText(conflict)==old &&
            File.ReadAllText(conflict+".bak")=="{}", "settings backup modified by another process");
        Console.WriteLine("OK old and new settings pair, original bytes, opt-ins, duplicate queue and concurrent writer");

        var disk = new CoverStore(root, 8);
        var path = Path.Combine(root,"Cache","Covers");
        Uri Key(int n) => new Uri("https://fixture.invalid/cover"+n);
        var bytes = new byte[] {1,2,3,4};
        disk.Save(Key(1),bytes,disk.Epoch);
        string initial = Directory.GetFiles(path).Single();
        disk.Save(Key(2),bytes,disk.Epoch);
        var files = Directory.GetFiles(path);
        foreach(var file in files)
        {
            var time = DateTime.UtcNow.AddHours(file==initial ? -3 : -1);
            File.SetLastWriteTimeUtc(file,time);
            File.SetLastAccessTimeUtc(file,time);
        }
        var fresh = File.GetLastWriteTimeUtc(initial);
        Require(disk.Read(Key(1))!=null && File.GetLastWriteTimeUtc(initial)==fresh,"cache read extended expiry");
        disk.Save(Key(3),bytes,disk.Epoch);
        Require(disk.Read(Key(1))!=null && disk.Read(Key(2))==null && disk.Read(Key(3))!=null &&
            disk.Size()==8,"most recently used disk cover was evicted");
        File.SetLastWriteTimeUtc(initial,DateTime.UtcNow.AddDays(-15));
        disk.Trim();
        Require(disk.Size()==4 && disk.Read(Key(1))==null,"read prevented fixed expiry");
        var report = new AppStorage(root).Measure();
        Require(report.Backups >= data.Length && report.Clearable==4 && report.Total>report.Backups && !report.Partial,
            "backup or cache accounting");
        Console.WriteLine("OK disk cover recency, fixed expiry, size and protected-backup accounting");
    }
}
