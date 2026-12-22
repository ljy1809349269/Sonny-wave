using System.Security.Cryptography;

namespace SonnyWave;

// Runs before either music provider opens WebView2. A queued change never
// rewrites a live profile. Commit the new pointer only after the copies verify.
internal static class CacheMigration
{
    internal static ProfileStorage Open(string home, string install, out string message)
    {
        message = "";
        var fallback = new ProfileStorage(home);
        ProfileStorage active;
        try
        {
            active = ProfileStorage.Read(home);
            if (!active.Custom && !active.Pending) return active;
            if (!active.Owned()) throw new IOException();
        }
        catch
        {
            message = "缓存目录暂不可用，正使用本机默认位置。请检查磁盘或在设置中恢复默认。";
            return fallback;
        }
        if (!active.Pending) return active;
        try
        {
            var dest = active.Allocate(install);
            if (!dest.Owned() || LocalFolders.Overlap(active.Web,dest.Web) ||
                LocalFolders.Overlap(active.Covers,dest.Covers)) throw new IOException();
            // Enumerate before copying so a link cannot cause partial migration.
            var list = ProfileFiles.Browser(active).Select(path => (file:path, root:active.Web, target:dest.Web))
                .Concat(ProfileFiles.Covers(active).Select(path => (file:path, root:active.Covers, target:dest.Covers))).ToArray();
            // If a fallback profile was used while this disk was unavailable,
            // never blend its login data into the other browser profile.
            var websites = list.Where(c => c.root == active.Web)
                .Select(c => Path.GetRelativePath(c.root,c.file)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (ProfileFiles.Browser(dest).Any(p => !websites.Contains(Path.GetRelativePath(dest.Web,p))))
                throw new IOException();
            var copies = new List<(string file,long size,long time)>();
            var created = new List<string>();
            try
            {
                foreach (var item in list)
                {
                    string file = item.file;
                    string path = Path.Combine(item.target,Path.GetRelativePath(item.root,file));
                    string parent = Path.GetDirectoryName(path)!;
                    if (!LocalFolders.Within(path,item.target) || !LocalFolders.Plain(parent,true) ||
                        !LocalFolders.Plain(Path.GetDirectoryName(file)!) || !LocalFolders.Regular(file)) throw new IOException();
                    Directory.CreateDirectory(parent);
                    var source = new FileInfo(file);
                    using var input = File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                    void Verify(string copy)
                    {
                        input.Position = 0;
                        using var other = File.OpenRead(copy);
                        if (input.Length != other.Length || !SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(other)))
                            throw new IOException();
                    }
                    if (LocalFolders.Regular(path)) Verify(path);
                    else
                    {
                        string temp = Path.Combine(parent,".sonny-" + Guid.NewGuid().ToString("N") + ".tmp");
                        try
                        {
                            using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            {
                                input.CopyTo(output);
                                output.Flush(true);
                            }
                            File.SetLastWriteTimeUtc(temp,source.LastWriteTimeUtc);
                            Verify(temp);
                            File.Move(temp,path,false);
                            created.Add(path);
                        }
                        finally { if (LocalFolders.Plain(parent) && LocalFolders.Regular(temp)) File.Delete(temp); }
                    }
                    copies.Add((file,source.Length,source.LastWriteTimeUtc.Ticks));
                }
                var saved = ProfileStorage.Read(home);
                if (!dest.Owned() || !active.Owned() || active.Ticket != saved.Ticket || active.Id != saved.Id ||
                    !LocalFolders.Same(saved.Next,active.Next)) throw new IOException();
                dest.Save();
            }
            catch
            {
                foreach (var path in created)
                    try { if (LocalFolders.Plain(Path.GetDirectoryName(path)!) && LocalFolders.Regular(path)) File.Delete(path); } catch { }
                try { ProfileFiles.Prune(dest); } catch { }
                throw;
            }
            bool leftover = false;
            foreach (var copy in copies)
            {
                try
                {
                    var info = new FileInfo(copy.file);
                    if (LocalFolders.Plain(info.DirectoryName!) && LocalFolders.Regular(info.FullName) &&
                        info.Length == copy.size && info.LastWriteTimeUtc.Ticks == copy.time) File.Delete(info.FullName);
                    else leftover = true;
                }
                catch { leftover = true; }
            }
            try { ProfileFiles.Prune(active); } catch { leftover = true; }
            message = leftover ? "新缓存目录已启用。旧目录有文件被占用，已保留。" : "已启用新的缓存目录。";
            return dest;
        }
        catch
        {
            message = "缓存迁移未完成，原位置仍在使用。请检查空间、权限和占用，重启后会重试。";
            return active;
        }
    }
}
