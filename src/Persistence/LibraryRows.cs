using Microsoft.Data.Sqlite;

namespace SonnyWave;

// One entry per occurrence. Two occurrences of a song may have different local
// matches or permissions in the public catalog. A song ID is never a primary key.
internal sealed record LibraryRows(string Key, int Position, string? Service, string? Id, string? Name, int Total, Song[] Songs, long Updated = 0, string? Cover = null)
{
    internal static Dictionary<string, LibraryRows> Capture(MusicLibrary library)
    {
        var result = new Dictionary<string, LibraryRows>();
        void Fixed(string key, List<Song> songs) => result.Add(key, new(key, -1, null, null, null, songs.Count, songs.ToArray()));
        Fixed("queue", library.Queue);
        Fixed("local", library.Local);
        Fixed("liked", library.Liked);
        Fixed("recent", library.Recent);
        var occurrences = new Dictionary<(string, string), int>();
        for (int n = 0; n < library.Lists.Count; n++)
        {
            var mix = library.Lists[n];
            var pair = (mix.Service, mix.Id);
            int sequence = occurrences.GetValueOrDefault(pair);
            occurrences[pair] = sequence + 1;
            string key = $"p:{mix.Service.Length}:{mix.Service}:{mix.Id}:{sequence}";
            result.Add(key, new(key, n, mix.Service, mix.Id, mix.Name, mix.Total, mix.Songs.ToArray(), mix.Updated, mix.Cover));
        }
        return result;
    }

    internal static bool Equivalent(MusicLibrary left, MusicLibrary right) =>
        left.Queue.SequenceEqual(right.Queue) && left.Local.SequenceEqual(right.Local) && left.Liked.SequenceEqual(right.Liked) &&
        left.Recent.SequenceEqual(right.Recent) && left.Lists.Count == right.Lists.Count &&
        left.Lists.Zip(right.Lists).All(pair =>
            (pair.First with { Songs = pair.Second.Songs }) == pair.Second && pair.First.Songs.SequenceEqual(pair.Second.Songs));

    internal static MusicLibrary Read(SqliteConnection db, SqliteTransaction transaction, int schema = 2)
    {
        var library = new MusicLibrary();
        var targets = new Dictionary<string, (List<Song> Songs, int Expected)>();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT id, position, service, external_id, name, total, size, " +
            (schema == 1 ? "0,NULL" : "updated,cover") + " FROM collections ORDER BY position";
        using (var rows = cmd.ExecuteReader())
        {
            while (rows.Read())
            {
                string key = rows.GetString(0);
                List<Song> songs;
                if (key is "local" or "liked" or "recent" || schema == 2 && key == "queue")
                {
                    songs = key switch { "queue" => library.Queue, "local" => library.Local, "liked" => library.Liked, _ => library.Recent };
                }
                else
                {
                    if (rows.GetInt32(1) != library.Lists.Count) throw new InvalidDataException();
                    songs = [];
                    library.Lists.Add(new MixList(rows.GetString(2), rows.GetString(3), rows.GetString(4), rows.GetInt32(5), songs, rows.GetInt64(7), rows.IsDBNull(8) ? null : rows.GetString(8)));
                }
                targets.Add(key, (songs, rows.GetInt32(6)));
            }
        }
        if (targets.Count != library.Lists.Count + (schema == 1 ? 3 : 4)) throw new InvalidDataException();
        cmd.CommandText = schema == 1 ?
            "SELECT owner, position, title, artist, album, external_id, path, art, online, cloud, 0 FROM entries ORDER BY owner, position" :
            """
            SELECT owner,position,title,artist,album,external_id,path,CASE WHEN has_art=1 THEN art ELSE NULL END,online,cloud,added
            FROM entries e JOIN tracks t ON t.track=e.track ORDER BY owner,position
            """;
        using (var rows = cmd.ExecuteReader())
        {
            while (rows.Read())
            {
                var songs = targets[rows.GetString(0)].Songs;
                if (rows.GetInt32(1) != songs.Count) throw new InvalidDataException();
                songs.Add(new Song(rows.GetString(2), rows.GetString(3), rows.GetString(4), rows.GetString(5),
                    rows.IsDBNull(6) ? null : rows.GetString(6), rows.IsDBNull(7) ? null : rows.GetString(7),
                    rows.IsDBNull(8) ? null : rows.GetBoolean(8), rows.GetBoolean(9), rows.GetInt64(10)));
            }
        }
        if (targets.Values.Any(t => t.Songs.Count != t.Expected)) throw new InvalidDataException();
        return library;
    }
}
