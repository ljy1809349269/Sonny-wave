#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SonnyWave
{
    // Shared by the .NET Framework installer and the desktop player. Neither a
    // playlist backup nor a restored settings.json can redirect the cache.
    internal static class LocalFolders
    {
        internal static bool Same(string a, string b) =>
            string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        internal static bool Within(string path, string parent) =>
            Same(path, parent) || path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        internal static bool Overlap(string a, string b) => Within(a,b) || Within(b,a);

        internal static bool Plain(string path, bool allowMissing = false)
        {
            for (var d = new DirectoryInfo(path); d != null; d = d.Parent)
            {
                try
                {
                    var attributes = File.GetAttributes(d.FullName);
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return false;
                }
                catch (FileNotFoundException) when (allowMissing && d.Parent != null) { }
                catch (DirectoryNotFoundException) when (allowMissing && d.Parent != null) { }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
            return true;
        }

        internal static bool Regular(string path) =>
            File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;

        // An absolute local destination, not a drive, device, network share,
        // alias, or a path containing a parent traversal. Never expand variables.
        internal static string Normalize(string raw)
        {
            string path = raw.Trim().Replace('/','\\').TrimEnd('\\');
            if (path.Length < 4 || path.Length > 180 || path[1] != ':' || path[2] != '\\' ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path.Substring(3).Split('\\').Any(p => p.Length == 0 || p.EndsWith(".") || p != p.Trim() ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    System.Text.RegularExpressions.Regex.IsMatch(p, @"^(CON|AUX|PRN|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
                throw new IOException("请使用本机磁盘上的文件夹，例如 D:\\Music\\Sonny wave。");
            var full = Path.GetFullPath(path);
            if (!Same(path,full)) throw new IOException("请使用完整目录名。");
            return full;
        }

        internal static string Check(string path, string home, bool cache, string? other, bool checkWrite)
        {
            path = Normalize(path);
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady || !Plain(path,true))
                throw new IOException("请选择可用的本地固定磁盘，不能使用链接或网络目录。");
            bool standard = cache && Same(path, Path.Combine(home,"Cache"));
            if ((!standard && Overlap(path, home)) || (!string.IsNullOrEmpty(other) && Overlap(path,other!)))
                throw new IOException("安装、缓存和个人数据目录需要分开，不能互相包含。");
            foreach (var folder in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
            {
                string reserved = Environment.GetFolderPath(folder);
                if (reserved.Length > 0 && Within(path, reserved))
                    throw new IOException("当前用户安装，请选择系统目录以外的可写位置。");
            }
            if (cache && !standard && !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                throw new IOException("网页资料需要访问保护，请选用本机 NTFS 磁盘。");
            if (checkWrite)
            {
                var parent = new DirectoryInfo(path);
                while (!parent.Exists) parent = parent.Parent ?? throw new IOException("目录不可用。");
                using (new FileStream(Path.Combine(parent.FullName, ".sonny-" + Guid.NewGuid().ToString("N") + ".tmp"),
                    FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)) { }
            }
            return path;
        }
    }

    internal sealed class ProfileStorage
    {
        internal const string StateName = "cache-location.txt";
        internal readonly string Home;
        internal string Standard => Path.Combine(Home, "Cache");
        internal readonly string Base;
        internal readonly string Id;
        internal readonly string Next;
        internal readonly string Ticket;
        internal bool Custom => Id.Length > 0;
        internal bool Pending => Next.Length > 0;
        internal string Selected => Pending ? Next : Base;
        internal string Area => Custom ? Path.Combine(Base,"SonnyWave-" + Id) : Standard;
        internal string Covers => Path.Combine(Area,"Covers");
        internal string Web => Path.Combine(Custom ? Area : Home, "Web");
        string Marker => Path.Combine(Area,".sonny-wave");
        string State => Path.Combine(Home,StateName);
        internal ProfileStorage(string home, string? folder = null, string id = "", string next = "", string ticket = "")
        {
            Home = Path.GetFullPath(home);
            Base = folder ?? Standard;
            Id = id;
            Next = next;
            Ticket = ticket;
        }

        internal static ProfileStorage Read(string home)
        {
            var regular = new ProfileStorage(home);
            if (!LocalFolders.Plain(home,true)) throw new IOException("个人数据目录不可用。");
            string[] fields;
            try
            {
                var file = new FileInfo(regular.State);
                if ((File.GetAttributes(file.FullName) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                    file.Length > 2048) throw new InvalidDataException();
                fields = File.ReadAllLines(file.FullName, new UTF8Encoding(false,true));
            }
            catch (FileNotFoundException) { return regular; }
            catch (DirectoryNotFoundException) { return regular; }
            if (fields.Length != 5 || fields[0] != "Sonny wave cache 1" ||
                (fields[3].Length == 0) != (fields[4].Length == 0) ||
                (fields[4].Length > 0 && !Guid.TryParseExact(fields[4],"N",out _)) ||
                (fields[1].Length == 0) != (fields[2].Length == 0) ||
                (fields[2].Length > 0 && !Guid.TryParseExact(fields[2],"N",out _))) throw new InvalidDataException();
            string? active = fields[1].Length == 0 ? null : LocalFolders.Normalize(fields[1]);
            if (active != null && LocalFolders.Overlap(active,regular.Home)) throw new InvalidDataException();
            string next = fields[3].Length == 0 ? "" : LocalFolders.Normalize(fields[3]);
            return new ProfileStorage(home,active,fields[2],next,fields[4]);
        }

        // Write a complete selection in one replacement. An interrupted change
        // leaves the previous profile active until migration can finish at startup.
        internal void Save()
        {
            if (!LocalFolders.Plain(Home,true)) throw new IOException();
            Directory.CreateDirectory(Home);
            string temp = State + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes("Sonny wave cache 1\n" + (Custom ? Base : "") + "\n" + Id + "\n" + Next + "\n" + Ticket + "\n");
                    file.Write(bytes,0,bytes.Length);
                    file.Flush(true);
                }
                if (LocalFolders.Regular(State)) File.Replace(temp, State, null);
                else File.Move(temp, State);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal ProfileStorage Request(string path, string install)
        {
            if (LocalFolders.Same(path,Selected)) return this;
            var target = LocalFolders.Same(path,Base) ? "" : LocalFolders.Check(path,Home,true,install,true);
            if (Custom && target.Length > 0 && LocalFolders.Overlap(Area,target))
                throw new IOException("请在当前缓存专用子目录之外选择新位置。");
            var update = new ProfileStorage(Home,Base,Id,target,target.Length == 0 ? "" : Guid.NewGuid().ToString("N"));
            update.Save();
            return update;
        }

        internal bool Owned()
        {
            if (!Custom) return LocalFolders.Plain(Home,true) && LocalFolders.Plain(Standard,true);
            if (!LocalFolders.Plain(Area) || !LocalFolders.Regular(Marker) || new FileInfo(Marker).Length > 128 ||
                File.ReadAllText(Marker) != "Sonny wave\n" + Id) return false;
            using var current = WindowsIdentity.GetCurrent();
            var policy = new DirectoryInfo(Area).GetAccessControl();
            var sid = current.User ?? throw new IOException();
            if (!sid.Equals(policy.GetOwner(typeof(SecurityIdentifier))) || !policy.AreAccessRulesProtected) return false;
            foreach (FileSystemAccessRule rule in policy.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !sid.Equals(rule.IdentityReference)) return false;
            return true;
        }

        internal ProfileStorage Allocate(string install)
        {
            var path = LocalFolders.Check(Next,Home,true,install,true);
            if (LocalFolders.Same(path,Standard)) return new ProfileStorage(Home);
            if (Custom && LocalFolders.Overlap(Area,path)) throw new IOException();
            var dest = new ProfileStorage(Home,path,Ticket);
            Directory.CreateDirectory(path);
            if (Directory.Exists(dest.Area) && dest.Owned()) return dest;
            if (!LocalFolders.Plain(path) || Directory.Exists(dest.Area)) throw new IOException();
            using var current = WindowsIdentity.GetCurrent();
            var sid = current.User ?? throw new IOException();
            var policy = new DirectorySecurity();
            policy.SetAccessRuleProtection(true,false);
            policy.SetOwner(sid);
            policy.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(dest.Area).Create(policy);
            using (var f = new FileStream(dest.Marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(f,new UTF8Encoding(false))) writer.Write("Sonny wave\n" + dest.Id);
            if (!dest.Owned()) throw new IOException();
            return dest;
        }

        internal void RemoveIfEmpty()
        {
            if (!Custom || !Owned() || Directory.EnumerateFileSystemEntries(Area).Any(p => !LocalFolders.Same(p,Marker))) return;
            File.Delete(Marker);
            Directory.Delete(Area,false);
        }
    }
}
