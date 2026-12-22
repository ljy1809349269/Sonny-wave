using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace SonnyWave.Distribution;

// A portable update is a local file chosen by the user. Inspect the package
// without launching it. Hashes detect damage, not publisher identity.
internal sealed class LocalUpdate : IDisposable
{
    internal const string ZipName = "Sonny wave.zip";
    internal const string DownloadName = "Sonny-wave-win-x64.zip";
    internal const string Checksums = "SHA256SUMS.txt";
    internal static string Root => Path.GetDirectoryName(Environment.ProcessPath!)!;
    internal static bool IsManaged(string root, string? registered)
    {
        if (string.IsNullOrWhiteSpace(registered) || !Path.IsPathFullyQualified(registered)) return false;
        try { return LocalFolders.Same(Path.GetFullPath(root),Path.GetFullPath(registered)); }
        catch (Exception) { return false; }
    }
    internal static bool InstallerManaged
    {
        get
        {
            if (IsManaged(Root, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Sonny wave Player"))) return true;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Sonny wave\Installer");
                return IsManaged(Root,key?.GetValue("InstallFolder") as string);
            }
            catch (Exception) { return true; } // Do not offer a ZIP replacement on a failed probe.
        }
    }
    internal string Current { get; }
    internal string Next { get; }
    internal string Version { get; }
    internal bool Rollback { get; }
    readonly string pending;
    bool handedOff;

    LocalUpdate(string current, string next, string version, bool rollback, string path)
    {
        Current = current; Next = next; Version = version; Rollback = rollback; pending = path;
    }

    static string Inspect(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.ProductName != "Sonny wave" || info.ProductVersion == null) throw new InvalidDataException();
        string version = info.ProductVersion.Split('+')[0];
        if (version.Length > 42 || !version.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
            throw new InvalidDataException();
        if (!System.Version.TryParse(version.Split('-')[0], out _)) throw new InvalidDataException();
        return version;
    }

    // Public updates take stable builds only. A previous release is selected
    // separately, using the retained local pair rather than the upgrade path.
    internal static bool Newer(string incoming, string installed)
    {
        if (incoming.Contains('-') || !System.Version.TryParse(incoming, out var next) ||
            !System.Version.TryParse(installed.Split('-')[0], out var current)) return false;
        return next > current || next == current && installed.Contains('-');
    }

    internal static LocalUpdate? Previous(string root)
    {
        var target = Path.Combine(root,VersionSlot.Entry);
        var location = VersionSlot.Location(root,false);
        var history = Path.Combine(location, VersionSlot.OldFile);
        if (!File.Exists(history)) return null;
        string current = VersionSlot.Hash(target);
        string expected = VersionSlot.Previous(root,current);
        if (!VersionSlot.IsDigest(expected)) throw new InvalidDataException();
        return new(current,expected,Inspect(history),true,history);
    }

    static string Expected(string manifest,string name)
    {
        string[] matches = File.ReadAllLines(manifest).Where(line => line.Length > 66 &&
            line[64..66] == "  " && string.Equals(line[66..],name,StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || !VersionSlot.IsDigest(matches[0][..64])) throw new InvalidDataException();
        return matches[0][..64].ToUpperInvariant();
    }

    internal static LocalUpdate InspectZip(string root, string filename, string installed)
    {
        var packageName = Path.GetFileName(filename);
        if (!string.Equals(packageName,ZipName,StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(packageName,DownloadName,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var manifest = Path.Combine(Path.GetDirectoryName(filename)!,Checksums);
        var details = new FileInfo(manifest);
        if (!details.Exists || details.Length is < 68 or > 4096 || details.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        string next = Expected(manifest,VersionSlot.Entry);
        string current = VersionSlot.Hash(Path.Combine(root,VersionSlot.Entry));
        using var stream = File.OpenRead(filename);
        if (stream.Length is < 1024 or > 250_000_000 ||
            Convert.ToHexString(SHA256.HashData(stream)) != Expected(manifest,packageName)) throw new InvalidDataException();
        stream.Position = 0;
        using var archive = new ZipArchive(stream,ZipArchiveMode.Read);
        if (archive.Entries.Count is < 1 or > 32) throw new InvalidDataException();
        var files = archive.Entries.Where(x => x.FullName == VersionSlot.Entry).ToList();
        if (files.Count != 1 || files[0].Length is < 1_000_000 or > 250_000_000) throw new InvalidDataException();
        var dir = VersionSlot.Location(root,true);
        var stage = Path.Combine(dir,Guid.NewGuid().ToString("N")+".check");
        try
        {
            // No path from the ZIP is ever extracted. Bound even malformed entries.
            using (var source = files[0].Open())
            using (var output = new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long left = files[0].Length;
                while (left > 0)
                {
                    int count = (int)Min(left,buffer.Length);
                    source.ReadExactly(buffer,0,count);
                    output.Write(buffer,0,count);
                    left -= count;
                }
                if (source.ReadByte() != -1) throw new InvalidDataException();
                output.Flush(true);
            }
            if (VersionSlot.Hash(stage) != next) throw new InvalidDataException();
            string version = Inspect(stage);
            if (next == current || !Newer(version,installed))
                throw new InvalidOperationException("请选择较新的正式版，旧版可用回退功能恢复。");
            var pending = Path.Combine(dir,next+".pending");
            if (File.Exists(pending) && VersionSlot.Hash(pending) != next) throw new InvalidDataException();
            File.Move(stage,pending,overwrite:true);
            return new(current,next,version,false,pending);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    internal static byte[] Helper()
    {
        using var src = typeof(LocalUpdate).Assembly.GetManifestResourceStream("SonnySwitch")
            ?? throw new InvalidDataException();
        var bytes = new byte[checked((int)src.Length)];
        src.ReadExactly(bytes);
        return bytes;
    }

    internal void Start()
    {
        if (InstallerManaged || handedOff || !string.Equals(Path.GetFileName(Environment.ProcessPath),
            VersionSlot.Entry,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        string folder = VersionSlot.Location(Root,true);
        if (VersionSlot.Hash(pending) != Next || VersionSlot.Hash(Environment.ProcessPath!) != Current ||
            !string.Equals(Path.GetDirectoryName(pending),folder,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var helper = Helper();
        string checksum = Convert.ToHexString(SHA256.HashData(helper));
        string exe = Path.Combine(folder,"switch-" + checksum + ".exe");
        if (!File.Exists(exe)) SafeFiles.Put(exe,helper);
        using var lease = File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (Convert.ToHexString(SHA256.HashData(lease)) != checksum) throw new InvalidDataException();
        var command = new ProcessStartInfo(exe) { UseShellExecute=false, WorkingDirectory=folder };
        command.ArgumentList.Add(Environment.ProcessId.ToString());
        command.ArgumentList.Add(Rollback ? "rollback" : "update");
        command.ArgumentList.Add(Current);
        command.ArgumentList.Add(Next);
        using var worker = Process.Start(command) ?? throw new IOException();
        handedOff = true;
    }

    public void Dispose()
    {
        if (Rollback || handedOff) return;
        try { if (File.Exists(pending) && VersionSlot.Hash(pending)==Next) File.Delete(pending); }
        catch { /* Leave unrecognized files untouched. */ }
    }
}
