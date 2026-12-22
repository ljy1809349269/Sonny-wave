namespace SonnyWave;

internal static class LocalMusic
{
    public static readonly string[] Formats = [".mp3", ".wav", ".flac", ".aac", ".wma", ".m4a", ".aif", ".aiff"];
    internal static Song Describe(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path), artist = "", album = "";
        var pair = name.Split(" - ", 2);
        if (pair.Length == 2) { artist = pair[0]; name = pair[1]; }
        try
        {
            using var file = TagLib.File.Create(path, TagLib.ReadStyle.None);
            var t = file.Tag;
            if (!string.IsNullOrWhiteSpace(t.Title)) name = t.Title;
            if (t.Performers.Length > 0) artist = string.Join(" / ", t.Performers);
            album = t.Album ?? "";
        }
        catch { }
        return new Song(name, artist, album, "", path, AddedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }
    internal static List<Song> Scan(IEnumerable<string> paths) => paths.Where(File.Exists)
        .Distinct(StringComparer.OrdinalIgnoreCase).Select(Describe).ToList();
}
