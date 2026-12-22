using System.IO.Compression;
using System.Text.Json;

namespace SonnyWave;

internal static class BackupArchive
{
    internal sealed record Snapshot(MusicLibrary Library, Settings Preferences);
    internal static Snapshot Read(string file)
    {
        using var archive = ZipFile.OpenRead(file);
        if (archive.Entries.Count != 2) throw new InvalidDataException("只支持 Sonny wave 导出的备份");
        byte[] Load(string name, int limit)
        {
            var entry = archive.GetEntry(name);
            if (entry == null || entry.Length < 2 || entry.Length > limit) throw new InvalidDataException();
            using var stream = entry.Open();
            var buffer = new byte[checked((int)entry.Length)];
            stream.ReadExactly(buffer);
            if (stream.ReadByte() != -1) throw new InvalidDataException();
            return buffer;
        }
        var library = LibraryStore.Parse(Load("library.json", 96 * 1024 * 1024));
        var settings = SettingsStore.Parse(Load("settings.json", 12 * 1024 * 1024));
        settings.Additional = null;
        // No archive extraction, executable paths or credentials. Imported links are
        // reconstructed by the supported platform after validating playlist identifiers.
        if (library.Lists.Any(x => x.Service is not (MusicServices.Net or MusicServices.QQ) ||
            !NetEaseProvider.ValidId(x.IsQQAlbum ? x.Id[MusicServices.AlbumPrefix.Length..] : x.Id)))
            throw new InvalidDataException("备份中存在未知歌单来源");
        static bool InvalidPath(string value) => !Path.IsPathFullyQualified(value) || !char.IsAsciiLetter(value[0]) ||
            value[1] != ':' || value.AsSpan(2).Contains(':') || !LocalMusic.Formats.Contains(Path.GetExtension(value), StringComparer.OrdinalIgnoreCase);
        if (settings.Files.Any(InvalidPath) || library.Queue.Concat(library.Local).Concat(library.Liked).Concat(library.Recent)
            .Concat(library.Lists.SelectMany(x => x.Songs)).Any(x => x.File != null && InvalidPath(x.File)))
            throw new InvalidDataException("备份中有不支持的本地文件路径");
        return new(library, settings);
    }

    // This is a portable export of the current state, separate from the untouched
    // pre-migration recovery data. No cookies, WebView2 profile, audio, or logs.
    internal static void Write(string destination, MusicLibrary library, byte[] preferences)
    {
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var data = archive.CreateEntry("library.json").Open()) JsonSerializer.Serialize(data, library);
                    using (var data = archive.CreateEntry("settings.json").Open()) data.Write(preferences);
                }
                stream.Flush(flushToDisk: true);
            }
            using (var verify = ZipFile.OpenRead(temp))
            {
                using var songs = verify.GetEntry("library.json")!.Open();
                var check = JsonSerializer.Deserialize<MusicLibrary>(songs) ?? throw new InvalidDataException();
                using var settings = verify.GetEntry("settings.json")!.Open();
                using var memory = new MemoryStream();
                settings.CopyTo(memory);
                if (!LibraryRows.Equivalent(library, check) || !preferences.AsSpan().SequenceEqual(memory.ToArray()))
                    throw new InvalidDataException("备份校验失败");
                _ = SettingsStore.Parse(preferences);
            }
            File.Move(temp, destination, overwrite: false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
