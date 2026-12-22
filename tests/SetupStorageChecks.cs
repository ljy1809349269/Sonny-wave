using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SonnyWave;
using SonnyWave.Distribution;
using SonnyWave.Setup;

internal static class SetupStorageChecks
{
    static void Check(bool value,string name)
    {
        if (!value) throw new Exception("Setup " + name);
        Console.WriteLine("OK " + name);
    }

    internal static Task Run(Widget ignored)
    {
        string root=Path.GetFullPath(Path.Combine(".check","setup-storage-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        string home=Path.Combine(root,"profile"), selected=Path.Combine(root,"缓存 data"), install=Path.Combine(root,"player");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(selected);
        string Write(string folder,string name)
        {
            string file=Path.GetFullPath(Path.Combine(folder,name));
            if (!LocalFolders.Within(file,root)) throw new InvalidOperationException();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file,name);
            return file;
        }
        var retained=new[]{Write(home,"song.mp3"),Write(home,"library-user.json"),Write(home,"book.zip"),
            Write(home,"Recovery/my-backup.zip"),Write(home,"Recovery/before-restore-not-a-guid.zip"),
            Write(selected,"photos.png"),Write(selected,".backup"),Write(selected,"music.flac"),
            Write(home,"Cache/Covers/other.cover"),Write(home,"Web/unrelated.txt")};
        var data=new[]{"settings.json","library.db","library.json","library.db-wal","library.db-shm","settings.json.bak",
            "events.log","events.log.1","Recovery/before-history-v2.db","Recovery/before-restore-"+Guid.NewGuid().ToString("N")+".zip"}
            .Select(name=>Write(home,name)).ToArray();
        string web=Write(home,"Web/EBWebView/WV2Profile_sonnymusic/Cache/main");
        string qq=Write(home,"Web/EBWebView/WV2Profile_sonnyqq/Code Cache/script");
        var song=new Uri("https://fixture.example/art");
        var artwork=new byte[]{1,3,5,6,9};
        var original=new AppStorage(home);
        original.CoverFiles.Save(song,artwork,original.CoverFiles.Epoch);
        Check(original.CoverFiles.Size()==artwork.Length && original.Measure().Script>0,"legacy profile and cover paths unchanged");
        Check(LocalUpdate.IsManaged(install,install.ToUpperInvariant()+"\\") && !LocalUpdate.IsManaged(root,install) &&
            !LocalUpdate.IsManaged(install,install+"-portable") && !LocalUpdate.IsManaged(install,null),"custom installation recognized without misclassifying portable copies");
        foreach(var blockedPath in new[]{home,Path.Combine(home,"Web"),root,LocalUpdate.Root,Path.Combine(LocalUpdate.Root,"cache")})
        {
            try {original.ChooseDirectory(blockedPath);throw new Exception("unsafe cache location");}catch(IOException){ }
        }
        Check(!File.Exists(Path.Combine(home,ProfileStorage.StateName)),"bad location never writes a setting");
        original.ChooseDirectory(selected);
        Check(!original.Location.Custom && ProfileStorage.Read(home).Pending && File.Exists(web),"defer until next start");
        original.ChooseDirectory(original.Location.Standard);
        Check(!ProfileStorage.Read(home).Pending && !new AppStorage(home).Location.Custom,"pending change can be canceled");
        original.ChooseDirectory(selected);
        using (File.Open(web,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            var blocked=new AppStorage(home);
            Check(!blocked.Location.Custom && blocked.Choice.Pending && blocked.LocationMessage.Contains("重试") &&
                File.Exists(web) && File.Exists(qq) && data.All(File.Exists),"locked old cache retains original and request");
        }
        var fresh=new AppStorage(home);
        string newWeb=Path.Combine(fresh.ProfilePath,"Cache","main");
        Check(fresh.Location.Custom && fresh.Location.Owned() && !fresh.Choice.Pending && LocalFolders.Within(fresh.Web,selected) &&
            File.Exists(newWeb) && !File.Exists(web) && !File.Exists(qq) &&
            File.Exists(Path.Combine(fresh.QQProfilePath,"Code Cache","script")) && fresh.Measure().Script>0 &&
            fresh.CoverFiles.Read(song)!.SequenceEqual(artwork),"both web profiles and artwork relocated under a private child folder");
        Check(data.All(File.Exists) && retained.All(File.Exists),"data and unrelated files untouched by relocation");
        fresh.CoverFiles.Trim(true);
        Check(fresh.CoverFiles.Size()==0 && fresh.Measure().Cache>0 && retained.All(File.Exists),"targeted cover clear only");
        fresh.ChooseDirectory(fresh.Location.Standard);
        string stale=Write(home,"Web/EBWebView/Default/Login Data");
        var split=new AppStorage(home);
        Check(split.Location.Custom && split.Choice.Pending && File.Exists(newWeb) && File.Exists(stale) &&
            !File.Exists(web),"distinct website profiles cannot be merged");
        File.Delete(stale);
        var reset=new AppStorage(home);
        Check(!reset.Location.Custom && !reset.Choice.Pending && File.Exists(web) && File.Exists(qq) &&
            !Directory.Exists(fresh.Location.Area) && retained.All(File.Exists),"return to default retains site profiles and unrelated files");
        reset.ChooseDirectory(selected);
        var alternate=new AppStorage(home);
        string area=alternate.Location.Area;
        string marker=Path.Combine(area,".sonny-wave");
        string content=File.ReadAllText(marker);
        File.WriteAllText(marker,"foreign");
        Check(!RemoveProfile.Erase(home) && data.All(File.Exists) && File.Exists(marker),
            "foreign marker stops deletion before touching the database");
        var unavailable=new AppStorage(home);
        Check(!unavailable.Location.Custom && unavailable.LocationMessage.Contains("不可用") &&
            ProfileStorage.Read(home).Custom && File.Exists(Path.Combine(alternate.ProfilePath,"Cache/main")),
            "unrecognized custom folder falls back without adopting or erasing it");
        File.WriteAllText(marker,content);
        alternate.CoverFiles.Save(song,artwork,alternate.CoverFiles.Epoch);
        string inside=Write(alternate.Location.Covers,"song.wav");
        string manual=Write(alternate.Location.Web,"EBWebView/export.zip");
        string browserSong=Write(alternate.Location.Web,"EBWebView/Music/song.mp3");
        var backup=Write(home,"Recovery/before-1.0.0.zip");
        using(File.Open(Path.Combine(home,"settings.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Check(!RemoveProfile.Erase(home) && data.All(File.Exists) && File.Exists(backup) &&
                File.Exists(Path.Combine(alternate.ProfilePath,"Cache/main")) && alternate.CoverFiles.Size() == artwork.Length,
                "locked preferences stop the entire erase before deleting any profile file");
        Check(RemoveProfile.Erase(home) && data.All(p=>!File.Exists(p)) && !File.Exists(backup) &&
            !File.Exists(Path.Combine(home,ProfileStorage.StateName)) && !File.Exists(Path.Combine(alternate.ProfilePath,"Cache/main")) &&
            !File.Exists(Path.Combine(alternate.QQProfilePath,"Code Cache/script")) && alternate.CoverFiles.Size()==0,
            "confirmed erase removes app-owned profile, session, recovery, cache and database files");
        Check(retained.All(File.Exists) && File.Exists(inside) && File.Exists(manual) && File.Exists(browserSong),
            "keep original tracks, exports, unknown files and custom parent");
        string locked=Write(home,"library.db");
        using(File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
            Check(!RemoveProfile.Erase(home) && File.Exists(locked),"blocked removal cannot silently report success");
        var testRoot=Path.Combine(root,"damaged");
        string bad=Write(testRoot,ProfileStorage.StateName);
        File.WriteAllText(bad,"tampered-data");
        var broken=new AppStorage(testRoot);
        Check(!broken.Location.Custom && File.ReadAllText(bad)=="tampered-data","malformed pointer does not redirect an app operation");
        return Task.CompletedTask;
    }
}
