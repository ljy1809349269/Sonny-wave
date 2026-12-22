using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SonnyWave.Distribution;

internal static partial class ReleaseGates
{
    // Exercise the same local ZIP inspection and replacement code as the
    // application. No executable from the input directory is launched here.
    internal static int PackageCycle(string package)
    {
        try
        {
            var root = Path.GetFullPath(Path.Combine(".check","package-cycle-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(root);
            string helper = Path.Combine(root, "version-helper.exe");
            File.WriteAllBytes(helper,LocalUpdate.Helper());
            using (var probe = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(helper)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                ArgumentList = { "--self-check" }, WorkingDirectory = root
            }))
                Require(probe != null && probe.WaitForExit(15000) && probe.ExitCode==0,"version helper unavailable");
            var first = Path.GetFullPath(VersionSlot.Entry);
            var target = Path.Combine(root,VersionSlot.Entry);
            var candidate = Path.GetFullPath(Path.Combine("src","bin","standalone",VersionSlot.Entry));
            var next = VersionSlot.Hash(candidate);
            var zip = Path.Combine(Path.GetFullPath(package), LocalUpdate.ZipName);
            string Number(string path) =>
                System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion!.Split('+')[0];
            var incoming = Number(candidate);
            if (File.Exists(first) && VersionSlot.Hash(first)==next)
            {
                var history = Path.Combine(VersionSlot.Location(Environment.CurrentDirectory,false), VersionSlot.OldFile);
                if (VersionSlot.Previous(Environment.CurrentDirectory,next).Length != 0) first = history;
            }

            void RejectAsUpgrade(string installed)
            {
                var active = VersionSlot.Hash(target);
                bool rejected = false;
                try { using var invalid = LocalUpdate.InspectZip(root,zip,installed); }
                catch (InvalidOperationException) { rejected=true; }
                Require(rejected && VersionSlot.Hash(target)==active,"unchanged or preview build treated as an upgrade");
            }
            if (!File.Exists(first) || VersionSlot.Hash(first)==next)
            {
                VersionSlot.Apply(root,candidate,"",next);
                RejectAsUpgrade(incoming);
                Console.WriteLine("OK first install and duplicate version rejected (no different local version)");
                return 0;
            }
            string installed = Number(first);
            string initial = VersionSlot.Hash(first);
            File.Copy(first,target);
            var directory = VersionSlot.Location(root,true);
            var saved = Path.Combine(directory,VersionSlot.OldFile);
            var sentinel = Path.Combine(root,"preserve.txt");
            File.WriteAllText(sentinel,"unrelated");
            if (LocalUpdate.Newer(incoming,installed))
            {
                string pending = Path.Combine(directory,next+".pending");
                using (var cancel = LocalUpdate.InspectZip(root,zip,installed))
                    Require(cancel.Current==initial && cancel.Version==incoming && cancel.Next==next &&
                        !cancel.Rollback && VersionSlot.Hash(pending)==next,"inspection mismatch");
                Require(!File.Exists(pending) && VersionSlot.Hash(target)==initial,"cancel did not discard staged update");
                var download = Path.Combine(root,LocalUpdate.DownloadName);
                File.Copy(zip,download);
                var sums = Path.Combine(root, LocalUpdate.Checksums);
                File.WriteAllText(sums,VersionSlot.Hash(download)+"  "+LocalUpdate.DownloadName+"\n"+next+"  "+VersionSlot.Entry+"\n");
                using (var fromGitHub = LocalUpdate.InspectZip(root,download,installed))
                    Require(fromGitHub.Next==next && fromGitHub.Version==incoming,"GitHub ZIP name not recognized");
                File.AppendAllText(sums,initial+"  "+LocalUpdate.DownloadName+"\n");
                bool duplicate=false;
                try { using var ignored=LocalUpdate.InspectZip(root,download,installed); }
                catch (InvalidDataException) { duplicate=true; }
                Require(duplicate && !File.Exists(pending) && VersionSlot.Hash(target)==initial,"ambiguous download manifest accepted");
                Console.WriteLine("OK GitHub release filename and conflicting SHA-256 rejected");
                using var update = LocalUpdate.InspectZip(root,zip,installed);
                VersionSlot.Apply(root,pending,update.Current,update.Next);
            }
            else
            {
                RejectAsUpgrade(installed);
                VersionSlot.Apply(root,candidate,initial,next);
            }
            RejectAsUpgrade(incoming);
            using (var rollback = LocalUpdate.Previous(root))
            {
                Require(rollback is { Rollback:true } && rollback.Current==next && rollback.Next==initial &&
                    rollback.Version==installed && Number(target)==incoming,"installed file or backup metadata mismatch");
                VersionSlot.Apply(root,saved,next,initial);
            }
            using (var redo = LocalUpdate.Previous(root))
            {
                Require(redo?.Version==incoming && redo.Next==next && Number(target)==installed &&
                    VersionSlot.Hash(target)==initial, "restore did not return the exact original executable");
                VersionSlot.Apply(root,saved,initial,next);
            }
            Require(VersionSlot.Hash(target)==next && VersionSlot.Hash(saved)==initial &&
                VersionSlot.Hash(first)==initial && File.ReadAllText(sentinel)=="unrelated" &&
                !Directory.EnumerateFiles(directory,"*.pending").Any() &&
                !Directory.EnumerateFiles(directory,"*.check").Any(), "unexpected files after update");
            Console.WriteLine($"OK isolated upgrade {installed} -> {incoming}, rollback and redo, stable ZIP rules and exact original preserved");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    static void Releases()
    {
        var root = Path.GetFullPath(Path.Combine(".check","release-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        string target = Path.Combine(root,VersionSlot.Entry);
        string candidate = Path.Combine(root,"build.bin");
        string other = Path.Combine(root,"unrelated.txt");
        File.WriteAllText(other,"keep");
        string Stage(string text)
        {
            File.WriteAllText(candidate,text,Encoding.UTF8);
            return VersionSlot.Hash(candidate);
        }
        var initial = Stage("first");
        VersionSlot.Apply(root,candidate,"",initial);
        string directory = VersionSlot.Location(root,false);
        string saved = Path.Combine(directory,VersionSlot.OldFile);
        string current = Stage("second");
        void Reject(Action apply)
        {
            var before = VersionSlot.Hash(target);
            try { apply(); throw new InvalidOperationException("damaged update succeeded"); }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { }
            Require(VersionSlot.Hash(target)==before && File.ReadAllText(other)=="keep", "update touched unrelated data");
        }
        Reject(()=>VersionSlot.Apply(root,candidate,current,initial));
        Reject(()=>VersionSlot.Apply(root,candidate,initial,initial));
        using(var occupied = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(()=>VersionSlot.Apply(root,candidate,initial,current));
        VersionSlot.Apply(root,candidate,initial,current);
        Require(VersionSlot.Previous(root,current)==initial,"previous version lost");
        string receipt=Path.Combine(directory,"versions.txt");
        string pending=Path.Combine(directory,"pending.txt");
        File.Move(receipt,pending);
        Require(VersionSlot.Previous(root,current)==initial,"lost after an interrupted receipt");
        VersionSlot.Apply(root,saved,current,initial);
        Require(VersionSlot.Hash(target)==initial && VersionSlot.Previous(root,initial)==current,"rollback mismatch");
        for(int i=0;i<12;i++)
        {
            var before=VersionSlot.Hash(target);
            var next=Stage("release "+i);
            VersionSlot.Apply(root,candidate,before,next);
            Require(VersionSlot.Previous(root,next)==before && Directory.GetFiles(directory,"*.bin").Length==1,
                "unbounded release history");
        }
        var live=VersionSlot.Hash(target);
        File.AppendAllText(saved,"changed");
        var another=Stage("refused");
        Reject(()=>VersionSlot.Apply(root,candidate,live,another));
        Require(VersionSlot.Previous(root,live)=="" && !Directory.GetFiles(directory,"*.stage").Any(),
            "corrupt rollback usable or stage left behind");
        Require(LocalUpdate.Newer("1.0.0","1.0.0-rc.17") && LocalUpdate.Newer("1.0.1","1.0.0") &&
            !LocalUpdate.Newer("1.0.1-rc.1","1.0.0") && !LocalUpdate.Newer("0.9.9","1.0.0") &&
            !LocalUpdate.Newer("1.0.0","1.0.0"),"stable version selection");

        string zip=Path.Combine(root, LocalUpdate.ZipName);
        using (var archive=ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using(var data=archive.CreateEntry(VersionSlot.Entry).Open())
                data.Write(RandomNumberGenerator.GetBytes(1_010_000));
            archive.CreateEntry("../unknown.txt");
        }
        var manifest=Path.Combine(root,LocalUpdate.Checksums);
        File.WriteAllText(manifest,VersionSlot.Hash(zip)+"  "+LocalUpdate.ZipName+"\n"+another+"  "+VersionSlot.Entry);
        Reject(()=>LocalUpdate.InspectZip(root,zip,"0.8.0"));
        File.AppendAllText(zip,"damaged");
        Reject(()=>LocalUpdate.InspectZip(root,zip,"0.8.0"));
        Require(!Directory.GetFiles(directory,"*.check").Any() && !Directory.GetFiles(directory,"*.pending").Any() &&
            !File.Exists(Path.Combine(root,"unknown.txt")) && LocalUpdate.Helper().Length > 10000,"update isolation");
        Console.WriteLine("OK fresh install, locked file, interrupted update, rollback, 12 upgrades, mismatched digests and local ZIP isolation");
    }
}
