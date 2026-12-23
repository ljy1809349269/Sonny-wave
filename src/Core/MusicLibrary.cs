using System.Text;

namespace SonnyWave;

internal sealed class MusicLibrary
{
    internal const int RecentLimit = 80;
    public List<MixList> Lists { get; set; } = [];
    public List<Song> Queue { get; set; } = [];
    public List<Song> Local { get; set; } = [];
    public List<Song> Liked { get; set; } = [];
    public List<Song> Recent { get; set; } = [];
    internal MusicLibrary Copy() => new()
    {
        Lists = Lists.ToList(), Queue = Queue.ToList(), Local = Local.ToList(), Liked = Liked.ToList(), Recent = Recent.ToList()
    };

    internal void Publish(MusicLibrary snapshot)
    {
        Lists = snapshot.Lists; Queue = snapshot.Queue; Local = snapshot.Local; Liked = snapshot.Liked; Recent = snapshot.Recent;
    }

    static string Key(string name) => new string(name.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    internal void AddFiles(List<Song> files)
    {
        var paths = files.Select(x => x.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Local.RemoveAll(x => paths.Contains(x.File));
        Local.AddRange(files);
        for (int i = 0; i < Lists.Count; i++) Lists[i] = Match(Lists[i]);
    }
    internal MixList Match(MixList list)
    {
        var map = Local.ToLookup(x => Key(x.Title));
        Song Assign(Song song)
        {
            var title = Key(song.Title);
            if (title == "") return song with { File = null };
            var artist = Key(song.Artist);
            var choices = map[title].Where(x => artist == "" || Key(x.Artist) == artist || x.Artist == "").ToArray();
            var exact = choices.Where(x => Key(x.Artist) == artist).ToArray();
            if (exact.Length != 0) choices = exact;
            if (choices.Length > 1 && song.Album.Length > 0) choices = choices.Where(x => Key(x.Album) == Key(song.Album)).ToArray();
            return song with { File = choices.Length == 1 ? choices[0].File : null };
        }
        return list with { Songs = list.Songs.Select(Assign).ToList() };
    }
    internal MixList Put(MixList incoming)
    {
        var list = Match(incoming) with { Updated = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        Lists.RemoveAll(x => x.Service == list.Service && x.Id == list.Id);
        Lists.Insert(0, list);
        return list;
    }
    internal void Played(Song item)
    {
        Recent.RemoveAll(x => x.Same(item));
        Recent.Insert(0, item);
        if (Recent.Count > RecentLimit) Recent.RemoveRange(RecentLimit, Recent.Count - RecentLimit);
    }
}
