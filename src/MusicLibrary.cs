using System.Text.Json;
using System.Text.Json.Serialization;

namespace SonnyWave;

internal interface ILibraryStore
{
    MusicLibrary Load();
    void Save(MusicLibrary library);
}

internal sealed class LibraryStore(string root) : ILibraryStore
{
    internal string Database { get; } = Path.Combine(root, "library.db");
    readonly string legacy = Path.Combine(root, "library.json");
    readonly string recovery = Path.Combine(root, "Recovery");
    readonly string settings = Path.Combine(root, "settings.json");
    string? id;
    long generation;
    Dictionary<string, LibraryRows> previous = new();
    internal int WrittenRows { get; private set; }
    internal bool Migrated { get; private set; }
    internal bool Reconciled { get; private set; }
    internal bool LegacyMismatch { get; private set; }

    internal static MusicLibrary Parse(byte[]? data)
    {
        if (data == null) return new();
        var options = new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        var value = JsonSerializer.Deserialize<MusicLibrary>(data, options) ?? throw new InvalidDataException();
        if (value.Queue == null || value.Lists == null || value.Local == null || value.Liked == null || value.Recent == null ||
            value.Lists.Any(p => p == null || p.Songs == null || p.Id == null || p.Name == null || p.Service == null))
            throw new InvalidDataException();
        if (value.Lists.SelectMany(x => x.Songs).Concat(value.Queue).Concat(value.Local).Concat(value.Recent).Concat(value.Liked)
            .Any(song => song == null || song.Id == null || song.Title == null || song.Artist == null || song.Album == null))
            throw new InvalidDataException("音乐库中有无效曲目");
        return value;
    }

    // Used by diagnostics. Never initializes, repairs or migrates the user's database.
    internal MusicLibrary ReadOnly() => File.Exists(Database)
        ? LibraryDatabase.Read(Database, readOnly: true).Library : Parse(SafeFiles.Read(legacy));

    internal MusicLibrary Fallback()
    {
        if (File.Exists(Database))
        {
            try { return LibraryDatabase.Read(Database, readOnly: true).Library; }
            catch (Exception) { }
        }
        foreach (var file in new[] { legacy, Path.Combine(recovery, "library.json") })
        {
            try { if (SafeFiles.Read(file) is byte[] bytes) return Parse(bytes); }
            catch (Exception) { }
        }
        return new();
    }

    public MusicLibrary Load()
    {
        id = null;
        Migrated = Reconciled = LegacyMismatch = false;
        var source = SafeFiles.Read(legacy);
        string digest = SafeFiles.Digest(source);
        var marker = Path.Combine(recovery, "library.migrated");
        if (!File.Exists(Database))
        {
            if (File.Exists(marker)) throw new InvalidDataException("未找到已迁移的数据库，保留现有备份");
            Migrate(source, digest);
            Migrated = source != null;
        }

        var result = LibraryDatabase.Read(Database);
        MusicLibrary? merged = null;
        if (source != null && digest != result.Digest)
        {
            LegacyMismatch = true;
            // A legacy build may have saved its own recent plays after the first
            // migration. Accept a strictly additive history only when the original
            // fingerprint and complete track order, names, files and rights still agree.
            if (!File.Exists(marker)) throw Conflict();
            var baseline = SafeFiles.Read(Path.Combine(recovery, "library.json"));
            if (result.Version == 2 && SafeFiles.Digest(baseline) != result.Digest)
                baseline = SafeFiles.Read(Path.Combine(recovery, "before-rc.library.json"));
            if (baseline == null || SafeFiles.Digest(baseline) != result.Digest) throw Conflict();
            merged = ReconcileLegacy(Parse(baseline), Parse(source), result.Library, result.Version == 2);
            LegacyMismatch = false;
        }
        SafeFiles.Preserve(marker, System.Text.Encoding.UTF8.GetBytes(result.Id));
        if (result.Version == 1 || merged != null)
        {
            LibraryDatabase.UpgradeOrReconcile(Database, recovery, settings, result.Library, result.Id,
                result.Generation, result.Version, result.Digest, merged, digest);
            Reconciled = merged != null;
            Migrated = result.Version == 1;
            result = LibraryDatabase.Read(Database);
        }
        previous = LibraryRows.Capture(result.Library);
        id = result.Id;
        generation = result.Generation;
        return result.Library;
    }

    // Only reconnect to the exact catalog visible in the read-only session.
    // Never migrate files or replace a changed library behind an open preview.
    internal bool ReopenUnchanged(MusicLibrary visible)
    {
        var result = LibraryDatabase.Read(Database, checkWritable: true);
        if (result.Version != 2 ||
            !File.ReadAllBytes(Path.Combine(recovery, "library.migrated")).AsSpan()
                .SequenceEqual(System.Text.Encoding.UTF8.GetBytes(result.Id)) ||
            SafeFiles.Digest(SafeFiles.Read(legacy)) != result.Digest ||
            !LibraryRows.Equivalent(result.Library, visible)) return false;
        previous = LibraryRows.Capture(result.Library);
        id = result.Id;
        generation = result.Generation;
        LegacyMismatch = false;
        return true;
    }

    static InvalidDataException Conflict() => new("旧版歌单在迁移后发生变化，保留两份数据");

    internal static MusicLibrary ReconcileLegacy(MusicLibrary baseline, MusicLibrary legacy, MusicLibrary current,
        bool currentIsV2 = false)
    {
        static bool SameCatalog(Song a, Song b) => a == (b with { Art = a.Art });
        // A playlist imported by the current app (e.g. QQ in front of NetEase)
        // must survive a pending legacy history merge. Compare only the original
        // identities in their original order. A duplicate original, missing playlist,
        // or any edit to the legacy catalog is still a conflict.
        var currentLists = current.Lists;
        if (currentIsV2 && current.Lists.Count > baseline.Lists.Count)
        {
            var originalKeys = baseline.Lists.Select(x => (x.Service, x.Id)).ToHashSet();
            currentLists = current.Lists.Where(x => originalKeys.Contains((x.Service, x.Id))).ToList();
        }
        // A v2 queue and new favorites belong exclusively to the current database.
        // Never import queue entries or favorite edits from a divergent legacy file.
        if (legacy.Queue.Count != 0 || (!currentIsV2 && current.Queue.Count != 0) || baseline.Queue.Count != 0 ||
            legacy.Recent.Count <= baseline.Recent.Count || legacy.Recent.Count > MusicLibrary.RecentLimit ||
            current.Recent.Count > MusicLibrary.RecentLimit ||
            !baseline.Local.SequenceEqual(legacy.Local) || !baseline.Liked.SequenceEqual(legacy.Liked) ||
            !baseline.Local.SequenceEqual(current.Local) || (!currentIsV2 && !baseline.Liked.SequenceEqual(current.Liked)) ||
            legacy.Lists.Count != baseline.Lists.Count || currentLists.Count != baseline.Lists.Count ||
            !baseline.Recent.All(song => legacy.Recent.Any(newer => SameCatalog(song, newer)))) throw Conflict();
        for (int i = 0; i < baseline.Lists.Count; i++)
        {
            var original = baseline.Lists[i];
            foreach (var candidate in new[] { legacy.Lists[i], currentLists[i] })
            {
                if ((candidate with { Songs = original.Songs }) != original ||
                    candidate.Songs.Count != original.Songs.Count ||
                    !original.Songs.Zip(candidate.Songs).All(p => SameCatalog(p.First, p.Second))) throw Conflict();
            }
        }
        if (currentIsV2)
        {
            var known = baseline.Lists.SelectMany(list => list.Songs).Concat(baseline.Local)
                .Concat(baseline.Liked).Concat(baseline.Recent).Select(song => song with { Art = null }).ToHashSet();
            if (legacy.Recent.Any(song => !known.Contains(song with { Art = null }))) throw Conflict();
            // Played() evicts the oldest rows when the window fills. After
            // validating the original catalog and the entire legacy delta, keep
            // that full window intact. UpgradeOrReconcile backs up both inputs
            // and records the new fingerprint even when no rows need changing.
            if (current.Recent.Count == MusicLibrary.RecentLimit) return current.Copy();
            if (baseline.Recent.Any(song => !current.Recent.Any(row => row.Same(song) || SameCatalog(row, song))))
                throw Conflict();
        }
        var result = current.Copy();
        if (baseline.Recent.SequenceEqual(current.Recent)) result.Recent = legacy.Recent.ToList();
        else
        {
            foreach (var item in legacy.Recent)
            {
                if (result.Recent.Any(x => x.Same(item) || SameCatalog(x, item))) continue;
                if (result.Recent.Count == MusicLibrary.RecentLimit)
                {
                    if (!currentIsV2) throw Conflict();
                    break;
                }
                result.Recent.Add(item);
            }
        }
        return result;
    }

    void Migrate(byte[]? data, string digest)
    {
        var library = Parse(data);
        var preferences = SafeFiles.Read(settings);
        Directory.CreateDirectory(root);
        SafeFiles.Preserve(Path.Combine(recovery, "library.json"), data);
        SafeFiles.Preserve(Path.Combine(recovery, "settings.json"), preferences);
        var staging = Database + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            LibraryDatabase.Create(staging, library, digest);
            var verified = LibraryDatabase.Read(staging, readOnly: true);
            if (verified.Digest != digest || !LibraryRows.Equivalent(library, verified.Library) ||
                SafeFiles.Digest(SafeFiles.Read(legacy)) != digest ||
                SafeFiles.Digest(SafeFiles.Read(settings)) != SafeFiles.Digest(preferences))
                throw new InvalidDataException("迁移校验未通过，原文件已保留");
            File.Move(staging, Database, overwrite: false);
        }
        finally
        {
            foreach (string path in new[] { staging, staging + "-journal" }) if (File.Exists(path)) File.Delete(path);
        }
    }

    public void Save(MusicLibrary library)
    {
        if (id == null) throw new InvalidOperationException("尚未打开音乐库");
        var current = LibraryRows.Capture(library);
        WrittenRows = LibraryDatabase.Save(Database, id, generation, previous, current);
        previous = current;
        generation++;
    }
}
