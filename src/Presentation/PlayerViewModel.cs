namespace SonnyWave;

// Keep the position in the original playlist as well as the filtered queue.
// Equal songs can have different row actions when a playlist has duplicates.
internal readonly record struct TrackPosition(bool Linked, int QueueIndex, string? ListKey, int SourceIndex, int Count, Song? Song, string? LocalFile = null)
{
    internal static TrackPosition From(Player source) => new(source.Linked, source.QueuePosition, source.Queue?.ListKey,
        source.Queue?.SourceIndex ?? source.Index, source.Queue?.Original.Count ?? source.Files.Count, source.CurrentCloud,
        source.Queue == null && !source.WaitingForRights && (uint)source.Index < source.Files.Count ? source.Files[source.Index] : null);
}

// A read model for the custom WPF renderer. It holds no transport or Windows handles.
// Metadata changes on a track/status event. Only the clock is sampled for each frame.
internal sealed class PlayerViewModel
{
    internal string Title { get; private set; } = "";
    internal string Artist { get; private set; } = "";
    internal string Byline { get; private set; } = "";
    internal BitmapSource? Cover { get; private set; }
    internal int Index { get; private set; }
    internal bool Linked { get; private set; }
    internal bool Busy { get; private set; }
    internal string Source { get; private set; } = "";
    internal string Identity { get; private set; } = "";
    internal bool Playing { get; private set; }
    internal double Seconds { get; private set; }
    internal double Duration { get; private set; }
    internal double Progress => Duration > 0 ? Clamp(Seconds / Duration, 0, 1) : 0;
    internal TrackPosition Position { get; private set; }
    Song? current;
    string? path;
    internal string? SelectionKey => Linked ? null : current?.Id ?? path;
    internal bool IsCurrent(Song song) => !Linked && (current?.Same(song) ?? (path != null && song.File == path));
    internal void Update(Player source)
    {
        Source = source.SourceLabel;
        Busy = source.Busy;
        Title = source.Title; Artist = source.Artist; Cover = source.Cover;
        Index = source.Index; Linked = source.Linked;
        Position = TrackPosition.From(source);
        current = Position.Song;
        Byline = !Linked && current?.Album is { Length: > 0 } album && album != Title && album != Artist
            ? $"{Artist}  ·  {album}" : Artist;
        path = !source.WaitingForRights && (uint)Index < source.Files.Count ? source.Files[Index] : null;
        Identity = Linked ? "external:" + (source.SourceId ?? "") + ":" + Title :
            current?.QQ == true ? "qq:" + current.Id : current?.Cloud == true ? "cloud:" + current.Id : "file:" + (current?.File ?? path ?? "");
        Sample(source);
    }
    internal void Sample(Player source)
    {
        Playing = source.Playing;
        Seconds = source.Seconds;
        Duration = source.Duration;
    }
}
