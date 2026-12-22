namespace SonnyWave;

internal static class MusicServices
{
    public const string Net = "网易云音乐", QQ = "QQ 音乐";
    // Keep numeric playlist keys intact. Only a resolved album's numeric ID is stored after this prefix.
    internal const string AlbumPrefix = "album:";
    internal static bool QQMid(string value) => value.Length == 14 && value.All(char.IsAsciiLetterOrDigit) && value.Any(char.IsAsciiLetter);
}

internal sealed record Song(string Title, string Artist, string Album, string Id, string? File = null, string? Art = null, bool? Online = null, bool Cloud = false, long AddedAt = 0)
{
    // Existing QQ rows carry their 14-character song MID. Local rows have no platform ID,
    // and Cloud remains the NetEase flag so older databases and backups still round-trip.
    internal bool QQ => !Cloud && MusicServices.QQMid(Id);
    internal bool HasSource => Cloud || QQ || File != null;
    // A matched file may also occur in the local library and on a different
    // service. Editing one favorite must not delete either other identity.
    internal bool SameFavorite(Song other) => Cloud == other.Cloud && QQ == other.QQ && Same(other);
    public bool Same(Song other) => Cloud && other.Cloud || QQ && other.QQ ? Id == other.Id : File != null && File == other.File;
}
internal sealed record MixList(string Service, string Id, string Name, int Total, List<Song> Songs, long Updated = 0, string? Cover = null)
{
    public string CountText => Total > Songs.Count ? $"{Songs.Count} / {Total} 首" : $"{Songs.Count} 首";
    internal bool IsQQAlbum => Service == MusicServices.QQ && Id.StartsWith(MusicServices.AlbumPrefix, StringComparison.Ordinal);
    internal string SourceLabel => IsQQAlbum ? "QQ 音乐 · 专辑" : Service;
    public string Page => IsQQAlbum ? $"https://i.y.qq.com/n2/m/share/details/album.html?albumId={Id[MusicServices.AlbumPrefix.Length..]}" :
        Service == MusicServices.QQ ? $"https://y.qq.com/n/ryqq/playlist/{Id}" : $"https://music.163.com/playlist?id={Id}";
    public string SongPage(Song song) => string.IsNullOrEmpty(song.Id) ? Page :
        Service == MusicServices.QQ ? $"https://y.qq.com/n/ryqq/songDetail/{Uri.EscapeDataString(song.Id)}" :
        $"https://music.163.com/song?id={Uri.EscapeDataString(song.Id)}";
}
