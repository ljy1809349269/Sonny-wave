using System.Threading;

namespace SonnyWave;

// A public fallback must never replace a saved selection while website
// sign-in and per-track grants are still being resolved.
internal sealed record DeferredSelection(IReadOnlyList<Song> Songs, int Index, double Seconds);

internal sealed partial class IndependentPlayback
{
    double resumeAt;
    internal DeferredSelection? Deferred { get; private set; }
    bool WaitingForRights => Deferred != null && Queue == null;
    internal bool RestoreQueue(IReadOnlyList<Song> songs, int index, double seconds)
    {
        if (disposed || songs.Count == 0) return false;
        index = Clamp(index, 0, songs.Count - 1);
        Reset();
        if (!Access.Allowed(songs[index]))
        {
            Deferred = new(songs.ToArray(), index, Max(0, seconds));
            index = -1;
            for (int i = 0; i < songs.Count; i++)
                if (Access.Allowed(songs[i])) { index = i; break; }
            if (index < 0)
            {
                Title = "队列暂不可播";
                Artist = "登录网易云或刷新权限";
                Cover = null;
                Changed?.Invoke();
                return true;
            }
            seconds = 0;
        }
        Queue = new SongQueue(songs, index, Access.Allowed);
        resumeAt = Max(0, seconds);
        CueCurrent();
        return true;
    }

    void CueCurrent()
    {
        if (Queue == null) return;
        var song = Queue.Current;
        Title = song.Title;
        Artist = song.Artist.Length == 0 ? "本地音乐" : song.Artist;
        Cover = null;
        if (song.Cloud || song.QQ && song.Art != null)
        {
            job = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            _ = SetArt(song, revision, job.Token);
        }
        Changed?.Invoke();
    }

    internal List<Song> QueueView(MusicLibrary library)
    {
        if (Queue != null) return Queue.Items;
        if (WaitingForRights || Files.Count == 0) return [];
        var tracks = library.Local.Where(x => x.File != null).ToLookup(x => x.File!, StringComparer.OrdinalIgnoreCase);
        return Files.Select(f => tracks[f].FirstOrDefault() ?? new Song(Path.GetFileNameWithoutExtension(f), "本地音乐", "", "", f)).ToList();
    }

    void AdoptFiles(MusicLibrary library)
    {
        if (Queue == null && !WaitingForRights && Files.Count > 0)
            Queue = new SongQueue(QueueView(library), Clamp(Index, 0, Files.Count - 1), Access.Allowed);
    }

    internal void Enqueue(MusicLibrary library, Song song, bool next)
    {
        if (disposed || !Access.Allowed(song)) return;
        ClearPreparation();
        if (Queue == null && Deferred is { } waiting)
        {
            var list = waiting.Songs.ToList();
            int index = next ? 0 : list.Count;
            list.Insert(index, song);
            RestoreQueue(list, index, 0);
            return;
        }
        Deferred = null;
        AdoptFiles(library);
        if (Queue == null) { RestoreQueue([song], 0, 0); return; }
        Queue.Insert(song, next, Access.Allowed);
        Changed?.Invoke();
    }

    internal void Move(MusicLibrary library, int from, int to)
    {
        ClearPreparation(); AdoptFiles(library);
        if (Queue != null && from != to) Deferred = null;
        Queue?.Move(from, to, Access.Allowed);
        Changed?.Invoke();
    }

    internal async Task Remove(MusicLibrary library, int index)
    {
        ClearPreparation(); AdoptFiles(library);
        if (Queue == null || (uint)index >= Queue.Items.Count) return;
        Deferred = null;
        if (Queue.Items.Count == 1) { ClearQueue(); return; }
        bool selected = index == Queue.Index;
        bool playing = Status.Playing;
        Queue.Remove(index, Access.Allowed);
        if (!selected) { Changed?.Invoke(); return; }
        Reset(keepQueue: true); resumeAt = 0;
        if (playing) await Play(Queue, Queue.Index, 1);
        else CueCurrent();
    }

    internal void ClearQueue()
    {
        ClearPreparation();
        Reset(); Files = []; Index = 0;
        Title = "Sea Glass"; Artist = "Sonny wave"; Cover = null;
        Changed?.Invoke();
    }

    internal Task Jump(int index)
    {
        if (WaitingForRights) return Task.CompletedTask;
        if (Queue == null) return (uint)index < Files.Count ? Open(index, true) : Task.CompletedTask;
        return (uint)index < Queue.Items.Count ? Play(Queue, index, 1) : Task.CompletedTask;
    }
}

internal sealed partial class Player
{
    internal DeferredSelection? Deferred => local.Deferred;
    internal bool WaitingForRights => Deferred != null && Queue == null;
    internal SongQueue? Queue => local.Queue;
    internal int QueuePosition => Queue?.Index ?? local.Index;
    internal List<Song> QueueView(MusicLibrary library) => local.QueueView(library);
    internal bool RestoreQueue(IReadOnlyList<Song> songs, int index, double seconds) => local.RestoreQueue(songs, index, seconds);
    internal void Enqueue(MusicLibrary library, Song song, bool next) => local.Enqueue(library, song, next);
    internal void MoveQueue(MusicLibrary library, int from, int to) => local.Move(library, from, to);
    internal Task RemoveQueue(MusicLibrary library, int index) { CommandVersion++; return local.Remove(library, index); }
    internal void ClearQueue() { CommandVersion++; local.ClearQueue(); }
    internal Task JumpQueue(int index)
    {
        CommandVersion++;
        Independent(false);
        return local.Jump(index);
    }
}
