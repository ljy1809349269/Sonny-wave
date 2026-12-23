using Microsoft.Data.Sqlite;

namespace SonnyWave;

// Uses Windows' own SQLite engine. No auxiliary server, native installer or background service.
internal static class LibraryDatabase
{
    const int ApplicationId = 0x53574C42;
    const int Schema = 2;
    // A shared track contains only catalog metadata. Every occurrence owns its local
    // match, anonymous availability, addition date, sequence and duplicate position.
    const string Tables = """
        CREATE TABLE collections (
            id TEXT PRIMARY KEY NOT NULL, position INTEGER NOT NULL, service TEXT, external_id TEXT,
            name TEXT, total INTEGER NOT NULL, size INTEGER NOT NULL CHECK(size >= 0),
            updated INTEGER NOT NULL, cover TEXT);
        CREATE TABLE tracks (
            track INTEGER PRIMARY KEY, title TEXT NOT NULL, artist TEXT NOT NULL, album TEXT NOT NULL,
            external_id TEXT NOT NULL, art TEXT NOT NULL, has_art INTEGER NOT NULL CHECK(has_art IN (0,1)),
            cloud INTEGER NOT NULL CHECK(cloud IN (0,1)),
            UNIQUE(external_id,cloud,title,artist,album,has_art,art));
        CREATE INDEX title_order ON tracks(title COLLATE NOCASE);
        CREATE INDEX artist_order ON tracks(artist COLLATE NOCASE);
        CREATE INDEX album_order ON tracks(album COLLATE NOCASE);
        CREATE TABLE entries (
            owner TEXT NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
            position INTEGER NOT NULL CHECK(position >= 0), track INTEGER NOT NULL REFERENCES tracks(track),
            path TEXT, online INTEGER CHECK(online IN (0,1)), added INTEGER NOT NULL,
            PRIMARY KEY(owner,position)) WITHOUT ROWID;
        CREATE INDEX track_refs ON entries(track);
        """;

    static LibraryDatabase()
    {
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        SQLitePCL.raw.FreezeProvider();
    }

    internal static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 2
        }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY;";
            if (mode != SqliteOpenMode.ReadOnly) cmd.CommandText += "PRAGMA synchronous=FULL;";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal static void Create(string file, MusicLibrary library, string digest)
    {
        using var db = Open(file, SqliteOpenMode.ReadWriteCreate);
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            PRAGMA application_id={ApplicationId};
            PRAGMA user_version={Schema};
            CREATE TABLE state (
                singleton INTEGER PRIMARY KEY CHECK(singleton=1), store_id TEXT NOT NULL,
                generation INTEGER NOT NULL, legacy_digest TEXT NOT NULL);
            INSERT INTO state VALUES(1, $store, 0, $digest);
            {Tables}
            """;
        cmd.Parameters.AddWithValue("$store", Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$digest", digest);
        cmd.ExecuteNonQuery();
        Write(db, tx, new(), LibraryRows.Capture(library));
        tx.Commit();
    }

    internal static void UpgradeOrReconcile(string file, string recovery, string settings, MusicLibrary source, string id,
        long generation, int version, string originalDigest, MusicLibrary? merged, string legacyDigest)
    {
        bool upgrade = version == 1;
        if (!upgrade && (version != Schema || merged == null)) throw new InvalidDataException();
        string prefix = upgrade ? "before-rc" : "before-history-v2";
        string legacy = Path.Combine(Path.GetDirectoryName(file)!, "library.json");
        // Keep the verified legacy file stable while committing its fingerprint and history.
        using var stable = merged == null ? null : new FileStream(legacy, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stable != null)
        {
            var bytes = new byte[checked((int)stable.Length)];
            stable.ReadExactly(bytes);
            if (SafeFiles.Digest(bytes) != legacyDigest) throw new InvalidDataException("旧版歌单已被其他程序更新");
            SafeFiles.Preserve(Path.Combine(recovery, prefix + ".library.json"), bytes);
        }
        using var db = Open(file, SqliteOpenMode.ReadWrite);
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(cmd.ExecuteScalar()) != version) throw new InvalidDataException();
        cmd.CommandText = "SELECT generation FROM state WHERE store_id=$id AND singleton=1";
        cmd.Parameters.AddWithValue("$id", id);
        if (cmd.ExecuteScalar() is not long actual || actual != generation) throw new InvalidDataException();
        cmd.Parameters.Clear();
        cmd.CommandText = "PRAGMA journal_mode";
        if (cmd.ExecuteScalar() is not string mode || !mode.Equals("delete", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("无法安全地备份当前数据库");
        // The immediate transaction blocks other writers. Preserve the exact files
        // before the first page changes and verify the backup using an independent reader.
        string backup = Path.Combine(recovery, prefix + ".db");
        using (var originalFile = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var bytes = new byte[checked((int)originalFile.Length)];
            originalFile.ReadExactly(bytes);
            SafeFiles.Preserve(backup, bytes);
        }
        SafeFiles.Preserve(Path.Combine(recovery, prefix + ".settings.json"), SafeFiles.Read(settings));
        if (!upgrade && File.Exists(settings + ".bak"))
            SafeFiles.Preserve(Path.Combine(recovery, prefix + ".settings.json.bak"), SafeFiles.Read(settings + ".bak"));
        var original = Read(backup, true);
        if (original.Version != version || original.Digest != originalDigest || original.Id != id ||
            original.Generation != generation || !LibraryRows.Equivalent(source, original.Library))
            throw new InvalidDataException("备份核对失败");
        var target = merged ?? source;
        if (upgrade)
        {
            cmd.CommandText = $"DROP TABLE entries; DROP TABLE collections; {Tables} PRAGMA user_version={Schema};";
            cmd.ExecuteNonQuery();
        }
        else
        {
            // Only recent plays may change. Verify the rest, including each duplicate
            // occurrence in the queue, before making any changes to the database.
            var comparison = target.Copy();
            comparison.Recent = source.Recent;
            if (!LibraryRows.Equivalent(source, comparison)) throw new InvalidDataException();
        }
        cmd.CommandText = "UPDATE state SET generation=generation+1, legacy_digest=$digest WHERE singleton=1";
        cmd.Parameters.AddWithValue("$digest", merged != null ? legacyDigest : originalDigest);
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException();
        Write(db, tx, upgrade ? new() : LibraryRows.Capture(source), LibraryRows.Capture(target));
        if (!LibraryRows.Equivalent(target, LibraryRows.Read(db, tx))) throw new InvalidDataException("升级校验未通过");
        cmd.CommandText = "PRAGMA foreign_key_check";
        if (cmd.ExecuteScalar() != null) throw new InvalidDataException();
        cmd.CommandText = "PRAGMA quick_check";
        if ((string?)cmd.ExecuteScalar() != "ok") throw new InvalidDataException();
        tx.Commit();
    }

    internal static (MusicLibrary Library, string Id, long Generation, string Digest, int Version) Read(
        string file, bool readOnly = false, bool checkWritable = false)
    {
        using var db = Open(file, readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite);
        // A retry must be able to acquire a writer lock. Do not probe by saving a
        // row or incrementing the generation, even when the library is empty.
        using var tx = db.BeginTransaction(deferred: !checkWritable);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        object? Scalar(string sql) { cmd.CommandText = sql; return cmd.ExecuteScalar(); }
        int version = Convert.ToInt32(Scalar("PRAGMA user_version"));
        if (Convert.ToInt32(Scalar("PRAGMA application_id")) != ApplicationId ||
            version is not (1 or Schema) ||
            (string?)Scalar("PRAGMA quick_check") != "ok" || Scalar("PRAGMA foreign_key_check") != null)
            throw new InvalidDataException("音乐库版本不兼容或校验失败");
        cmd.CommandText = "SELECT store_id, generation, legacy_digest FROM state WHERE singleton=1";
        string id, digest; long generation;
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read()) throw new InvalidDataException();
            id = row.GetString(0); generation = row.GetInt64(1); digest = row.GetString(2);
        }
        var library = LibraryRows.Read(db, tx, version);
        tx.Commit();
        return (library, id, generation, digest, version);
    }

    internal static int Save(string file, string id, long generation, Dictionary<string, LibraryRows> previous,
        Dictionary<string, LibraryRows> current)
    {
        using var db = Open(file, SqliteOpenMode.ReadWrite);
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(cmd.ExecuteScalar()) != Schema) throw new InvalidDataException("音乐库版本已变更");
        cmd.CommandText = "PRAGMA application_id";
        if (Convert.ToInt32(cmd.ExecuteScalar()) != ApplicationId) throw new InvalidDataException("音乐库标识已变更");
        cmd.CommandText = "UPDATE state SET generation=generation+1 WHERE singleton=1 AND store_id=$id AND generation=$revision";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$revision", generation);
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException("音乐库已在其他位置更新，请重新打开");
        var written = Write(db, tx, previous, current);
        tx.Commit();
        return written;
    }

    static int Write(SqliteConnection db, SqliteTransaction tx, Dictionary<string, LibraryRows> previous,
        Dictionary<string, LibraryRows> current)
    {
        using var cmd = db.CreateCommand();
        using var insert = db.CreateCommand();
        cmd.Transaction = insert.Transaction = tx;
        void Execute(string sql, params object?[] values)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = sql;
            for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("$p" + i, values[i] ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        foreach (var key in previous.Keys.Except(current.Keys)) Execute("DELETE FROM collections WHERE id=$p0", key);
        using var track = db.CreateCommand();
        track.Transaction = tx;
        track.CommandText = """
            INSERT OR IGNORE INTO tracks(title,artist,album,external_id,art,has_art,cloud)
                VALUES($t,$a,$b,$i,$r,$h,$c);
            SELECT track FROM tracks WHERE external_id=$i AND cloud=$c AND title=$t AND artist=$a
                AND album=$b AND has_art=$h AND art=$r;
            """;
        foreach (var name in new[] { "$t", "$a", "$b", "$i", "$r", "$h", "$c" })
            track.Parameters.Add(new SqliteParameter(name, DBNull.Value));
        track.Prepare();
        insert.CommandText = "INSERT OR REPLACE INTO entries(owner,position,track,path,online,added) VALUES($o,$p,$k,$f,$s,$d)";
        foreach (var name in new[] { "$o", "$p", "$k", "$f", "$s", "$d" })
            insert.Parameters.Add(new SqliteParameter(name, DBNull.Value));
        insert.Prepare();
        bool prune = previous.Keys.Except(current.Keys).Any();
        int written = 0;
        foreach (var (key, set) in current)
        {
            previous.TryGetValue(key, out var old);
            bool sameSongs = old != null && old.Songs.AsSpan().SequenceEqual(set.Songs);
            if (sameSongs && set == (old! with { Songs = set.Songs })) continue;
            if (old == null)
                Execute("INSERT INTO collections(id, position, service, external_id, name, total, size, updated, cover) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8)",
                    key, set.Position, set.Service, set.Id, set.Name, set.Total, set.Songs.Length, set.Updated, set.Cover);
            else
                Execute("UPDATE collections SET position=$p1,service=$p2,external_id=$p3,name=$p4,total=$p5,size=$p6,updated=$p7,cover=$p8 WHERE id=$p0",
                    key, set.Position, set.Service, set.Id, set.Name, set.Total, set.Songs.Length, set.Updated, set.Cover);
            if (sameSongs) continue;
            if (old != null)
            {
                prune = true;
                if (old.Songs.Length > set.Songs.Length)
                    Execute("DELETE FROM entries WHERE owner=$p0 AND position >= $p1", key, set.Songs.Length);
            }
            var p = insert.Parameters;
            p[0].Value = key;
            for (int i = 0; i < set.Songs.Length; i++)
            {
                var song = set.Songs[i];
                if (old != null && i < old.Songs.Length && old.Songs[i] == song) continue;
                var t = track.Parameters;
                t[0].Value = song.Title;
                t[1].Value = song.Artist;
                t[2].Value = song.Album;
                t[3].Value = song.Id;
                t[4].Value = song.Art ?? "";
                t[5].Value = song.Art != null;
                t[6].Value = song.Cloud;
                p[1].Value = i;
                p[2].Value = track.ExecuteScalar() ?? throw new InvalidDataException();
                p[3].Value = (object?)song.File ?? DBNull.Value;
                p[4].Value = (object?)song.Online ?? DBNull.Value;
                p[5].Value = song.AddedAt;
                insert.ExecuteNonQuery();
                written++;
            }
        }
        if (prune) Execute("DELETE FROM tracks WHERE NOT EXISTS (SELECT 1 FROM entries WHERE entries.track=tracks.track)");
        return written;
    }
}
