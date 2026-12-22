namespace SonnyWave;

internal enum PlaybackMode { Independent, Waiting, Connected, Disconnected }
internal enum TransportState { Idle, Loading, Ready, Playing, Paused, Failed }

internal readonly record struct PlaybackStatus(PlaybackMode Mode, TransportState State)
{
    internal bool Linked => Mode != PlaybackMode.Independent;
    internal bool Playing => State == TransportState.Playing;
    internal bool Busy => State == TransportState.Loading;
}

// Keep the selected occurrence in the source, even when rights change for earlier songs.
internal sealed class SongQueue
{
    readonly List<Song> source;
    int priority = -1;
    internal int Revision { get; private set; }
    internal string? ListKey { get; init; }
    internal int SourceIndex => positions[Index];
    internal IReadOnlyList<Song> Original => source;
    readonly List<int> positions = [];
    internal List<Song> Items { get; } = [];
    internal int Index { get; private set; }
    internal Song Current => Items[Index];

    internal SongQueue(IReadOnlyList<Song> songs, int selected, Func<Song, bool> allowed)
    {
        source = songs.ToList();
        if (!Build(selected, allowed)) throw new ArgumentException("Selected song unavailable.", nameof(selected));
    }

    bool Build(int selected, Func<Song, bool> allowed)
    {
        if ((uint)selected >= source.Count || !allowed(source[selected])) return false;
        Items.Clear();
        positions.Clear();
        for (int i = 0; i < source.Count; i++)
        {
            if (i != selected && !allowed(source[i])) continue;
            if (i == selected) Index = Items.Count;
            Items.Add(source[i]);
            positions.Add(i);
        }
        return true;
    }

    internal bool Reconcile(Func<Song, bool> allowed) => Build(positions[Index], allowed);
    internal void Select(int index)
    {
        Index = (uint)index < Items.Count ? index : throw new ArgumentOutOfRangeException(nameof(index));
        priority = -1;
    }

    internal int Following(int direction, bool shuffle)
    {
        if (direction > 0 && priority >= 0 && positions.IndexOf(priority) is int i && i >= 0) return i;
        return Next(Index, Items.Count, direction, shuffle);
    }

    internal void Insert(Song song, bool next, Func<Song, bool> allowed)
    {
        if (!allowed(song)) throw new ArgumentException("Cannot queue this song");
        int current = SourceIndex;
        source.Insert(next ? current + 1 : source.Count, song);
        if (next) priority = current + 1;
        Revision++;
        Build(current, allowed);
    }

    internal void Move(int from, int to, Func<Song, bool> allowed)
    {
        if ((uint)from >= Items.Count || (uint)to >= Items.Count || from == to) return;
        int current = SourceIndex;
        int a = positions[from], b = positions[to];
        var item = source[a];
        source.RemoveAt(a);
        priority = -1;
        source.Insert(b, item);
        if (current == a) current = b;
        else if (a < current && current <= b) current--;
        else if (b <= current && current < a) current++;
        Revision++;
        Build(current, allowed);
    }

    // The owner handles removing the final visible item as an explicit clear.
    internal void Remove(int at, Func<Song, bool> allowed)
    {
        if ((uint)at >= Items.Count || Items.Count == 1) throw new ArgumentOutOfRangeException(nameof(at));
        int keep = at == Index ? positions[(Index + 1) % Items.Count] : SourceIndex;
        int removed = positions[at];
        source.RemoveAt(removed);
        if (priority == removed) priority = -1;
        else if (priority > removed) priority--;
        Revision++;
        Build(keep - (removed < keep ? 1 : 0), allowed);
    }

    internal static int Next(int at, int length, int direction, bool shuffle)
    {
        if (length < 1) throw new ArgumentOutOfRangeException(nameof(length));
        if (shuffle && length > 1) return (at + Random.Shared.Next(1, length)) % length;
        return (at + Math.Sign(direction) + length) % length;
    }
}
