namespace SonnyWave;

// One background writer, even when the user imports, changes favorites and changes
// tracks concurrently. No application dispatcher is required to finish pending writes.
internal sealed class LibraryWriter(ILibraryStore store, MusicLibrary initial)
{
    readonly object gate = new();
    Task tail = Task.CompletedTask;
    MusicLibrary committed = initial;
    long sequence;
    bool closing;

    internal Task<(long Sequence, MusicLibrary Snapshot)> Edit(Action<MusicLibrary> change)
    {
        lock (gate)
        {
            if (closing) throw new ObjectDisposedException(nameof(LibraryWriter));
            var prior = tail;
            var next = Task.Run(async () =>
            {
                // The previous caller observes its own failure. Retry from the last commit.
                try { await prior.ConfigureAwait(false); } catch { }
                var candidate = committed.Copy();
                change(candidate);
                store.Save(candidate);
                committed = candidate;
                return (++sequence, candidate);
            });
            tail = next;
            return next;
        }
    }

    internal async Task<MusicLibrary> Snapshot()
    {
        Task pending;
        lock (gate) pending = tail;
        await pending.ConfigureAwait(false);
        return committed.Copy();
    }

    internal Task Finish()
    {
        lock (gate) { closing = true; return tail; }
    }
}
