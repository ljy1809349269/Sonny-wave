using System.Security.Cryptography;

namespace SonnyWave;

internal static class SafeFiles
{
    // Missing is different from unreadable. File.Exists alone hides access errors.
    internal static byte[]? Read(string file)
    {
        try { return File.ReadAllBytes(file); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static string Digest(byte[]? bytes) => bytes == null ? "" : Convert.ToHexString(SHA256.HashData(bytes));

    internal static void Put(string file, byte[] bytes, string? backup = null) => Write(file, bytes, backup, false);
    internal static void PutCache(string file, byte[] bytes) => Write(file, bytes, null, true);

    static void Write(string file, byte[] bytes, string? backup, bool replaceCache)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (backup != null && File.Exists(file)) File.Replace(temp, file, backup);
            else File.Move(temp, file, overwrite: replaceCache);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void Preserve(string file, byte[]? bytes)
    {
        if (bytes == null) return;
        if (!File.Exists(file)) Put(file, bytes);
        if (!(Read(file) ?? []).AsSpan().SequenceEqual(bytes))
            throw new IOException("现有备份与原文件不一致，已停止迁移");
    }
}
