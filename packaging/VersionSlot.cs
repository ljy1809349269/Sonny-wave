// Shared by the desktop app, the post-exit helper and the workspace publisher.
// Keep this file compatible with the inbox .NET Framework 4.x C# compiler.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SonnyWave.Distribution
{
    public static class VersionSlot
    {
        public const string Entry = "Sonny wave.exe";
        public const string DirectoryName = ".rollback";
        public const string OldFile = "previous.bin";

        public static bool IsDigest(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        static void NoLink(string name)
        {
            if ((File.GetAttributes(name) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A linked release file cannot be replaced.");
        }

        public static string Hash(string file)
        {
            NoLink(file);
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        public static string Location(string root, bool create)
        {
            if (!Path.IsPathRooted(root)) throw new IOException("A full release path is required.");
            NoLink(root);
            var directory = Path.Combine(root, DirectoryName);
            if (create) Directory.CreateDirectory(directory);
            if (Directory.Exists(directory)) NoLink(directory);
            return directory;
        }

        // Only a receipt for this exact active executable can select a backup.
        // The pending receipt also covers a power loss between both atomic moves.
        public static string Previous(string root, string active)
        {
            if (!IsDigest(active)) return "";
            var directory = Location(root, false);
            var old = Path.Combine(directory, OldFile);
            if (!File.Exists(old)) return "";
            foreach (string name in new[] { "pending.txt", "versions.txt" })
            {
                string receipt = Path.Combine(directory, name);
                if (!File.Exists(receipt)) continue;
                NoLink(receipt);
                if (new FileInfo(receipt).Length > 160) continue;
                var pair = File.ReadAllLines(receipt, Encoding.ASCII);
                if (pair.Length == 2 && pair[0] == active && IsDigest(pair[1]) &&
                    pair[1] != active && Hash(old) == pair[1]) return pair[1];
            }
            return "";
        }

        public static bool Active(string root)
        {
            var target = Path.Combine(root, Entry);
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("Sonny wave"))
            {
                using (process)
                {
                    try
                    {
                        var module = process.MainModule;
                        if (module != null && string.Equals(module.FileName, target,
                            StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            return false;
        }

        static void WritePair(string receipt, string next, string old)
        {
            string temp = receipt + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var pair = Encoding.ASCII.GetBytes(next + "\n" + old + "\n");
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(pair, 0, pair.Length);
                    stream.Flush(true);
                }
                if (File.Exists(receipt)) { NoLink(receipt); File.Replace(temp, receipt, null); }
                else File.Move(temp, receipt);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static void Finish(string pending, string receipt)
        {
            if (File.Exists(receipt)) { NoLink(receipt); File.Replace(pending, receipt, null); }
            else File.Move(pending, receipt);
        }

        public static void Apply(string root, string input, string active, string next)
        {
            if ((!IsDigest(active) && active != "") || !IsDigest(next))
                throw new InvalidDataException("Invalid release digest.");
            var directory = Location(root, true);
            string target = Path.Combine(root, Entry);
            string old = Path.Combine(directory, OldFile);
            string receipt = Path.Combine(directory, "versions.txt");
            string pending = Path.Combine(directory, "pending.txt");
            string stage = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".stage");
            var lease = Path.Combine(directory, "release.lock");
            if (File.Exists(lease)) NoLink(lease);
            using (new FileStream(lease, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                if (Active(root)) throw new IOException("Exit the player first.");
                if (Hash(input) != next || (active == "" ? File.Exists(target) : Hash(target) != active))
                    throw new InvalidDataException("Release changed.");
                if (active == next) return;
                if (File.Exists(old))
                {
                    string verified = Previous(root, active);
                    if (verified.Length == 0) throw new InvalidDataException("Unrecognized rollback file. Nothing replaced.");
                    // Complete a previous receipt interrupted just after Replace.
                    WritePair(receipt, active, verified);
                }
                try
                {
                    using (var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        source.CopyTo(output);
                        output.Flush(true);
                    }
                    if (Hash(stage) != next || Active(root)) throw new IOException("Staged release unavailable.");
                    if (active == "") File.Move(stage, target);
                    else
                    {
                        WritePair(pending, next, active);
                        if (Hash(target) != active) throw new InvalidDataException("Player changed while staging.");
                        File.Replace(stage, target, old);
                        if (Hash(old) != active) throw new InvalidDataException("Old release checksum mismatch.");
                        Finish(pending, receipt);
                    }
                    if (Hash(target) != next) throw new InvalidDataException("Release copy mismatch.");
                }
                finally { if (File.Exists(stage)) File.Delete(stage); }
            }
        }
    }
}
