#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SonnyWave.Setup
{
    // Called from the MSI only after successful removal and explicit consent.
    // The root is derived from the current Windows user, never an MSI property.
    internal static class RemoveProfile
    {
        static readonly string[] Data =
        {
            "library.db","library.db-wal","library.db-shm","library.db-journal","library.json",
            "settings.json","settings.json.bak","events.log","events.log.1"
        };
        static readonly string[] Recovery =
        {
            "library.json","settings.json","library.migrated","before-rc.db","before-rc.settings.json","before-rc.library.json",
            "before-history-v2.db","before-history-v2.settings.json","before-history-v2.settings.json.bak","before-history-v2.library.json",
            "before-1.0.0.profile.zip","before-1.0.0.zip","before-1.0.0.settings.json","before-1.0.0.settings.json.bak"
        };
        internal static bool Erase(string home)
        {
            try
            {
                if (!LocalFolders.Plain(home,true)) return false;
                if (!Directory.Exists(home)) return true;
                var state = ProfileStorage.Read(home);
                var caches = new List<ProfileStorage> { new ProfileStorage(home) };
                if (state.Custom) caches.Add(state);
                if (state.Pending && !LocalFolders.Same(state.Next,state.Standard))
                {
                    var staging = new ProfileStorage(home,state.Next,state.Ticket);
                    if (Directory.Exists(staging.Area)) caches.Add(staging);
                }
                var files = new List<string>();
                foreach (var cache in caches)
                {
                    if (!cache.Owned()) return false;
                    files.AddRange(ProfileFiles.Browser(cache));
                    files.AddRange(ProfileFiles.Covers(cache));
                }
                var recovery = Path.Combine(home,"Recovery");
                if (!LocalFolders.Plain(recovery,true)) return false;
                if (Directory.Exists(recovery))
                {
                    files.AddRange(Recovery.Select(name => Path.Combine(recovery,name)));
                    files.AddRange(Directory.EnumerateFiles(recovery,"before-restore-*.zip")
                        .Where(path => Regex.IsMatch(Path.GetFileName(path),@"\Abefore-restore-[a-fA-F0-9]{32}\.zip\z")));
                }
                files.AddRange(Data.Select(item => Path.Combine(home,item)));
                // Preflight all files before removing any of them. A busy
                // database or browser must not cause partial profile loss.
                string pointer = Path.Combine(home,ProfileStorage.StateName);
                foreach (var path in files.Concat(new[]{pointer}))
                {
                    if (!File.Exists(path)) continue;
                    if (!LocalFolders.Regular(path) || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) return false;
                    using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                }
                void Unlink(string path)
                {
                    if (!File.Exists(path)) return;
                    if (!LocalFolders.Plain(Path.GetDirectoryName(path)!) || !LocalFolders.Regular(path)) throw new IOException();
                    File.Delete(path);
                }
                foreach (var file in files) Unlink(file);
                foreach (var cache in caches) ProfileFiles.Prune(cache);
                ProfileFiles.Empty(recovery);
                Unlink(pointer);
                ProfileFiles.Empty(home);
                return true;
            }
            catch { return false; }
        }
    }
}
