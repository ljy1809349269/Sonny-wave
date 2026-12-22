using System.Threading;

namespace SonnyWave;

// The anonymous flags in the catalog never change when a user signs in.
// The overlay of per-account decisions lives only as long as this session.
internal sealed class AccountAccess
{
    internal AccountHearts Hearts { get; } = new();
    long generation;
    string profile = "";
    long nextFullCheck;
    internal bool NeedsCheck => SignedIn && Environment.TickCount64 >= nextFullCheck;
    internal MusicAccount? Session { get; private set; }
    internal string Caption => Session?.Label ?? "网易云登录";
    internal bool SignedIn => Session?.Verified == true;
    internal IReadOnlyDictionary<string, bool> Rights { get; private set; } = new Dictionary<string, bool>();
    // Recommendations are ephemeral. Keep their decisions out of the shared
    // catalog and its persisted 'Online' field. Full checks take precedence.
    IReadOnlyDictionary<string, bool>? discovery;
    internal void DiscoveryRights(MusicAccount? account, IReadOnlyDictionary<string, bool>? decisions = null,
        IEnumerable<Song>? activeQueue = null)
    {
        if (decisions == null) { discovery = null; return; }
        if (account != Session || account?.Verified != true || profile != account.ProfileKey)
            throw new OperationCanceledException();
        // Looking at another recommendation cannot remove still-valid grants
        // for the currently playing list. Keep only this view and that queue.
        var next = new Dictionary<string, bool>(decisions);
        if (discovery != null && activeQueue != null)
            foreach (var song in activeQueue)
                if (song.Cloud && discovery.TryGetValue(song.Id, out bool granted)) next.TryAdd(song.Id, granted);
        discovery = next;
    }
    internal bool? Status(Song song) => song.Cloud && SignedIn && profile == Session!.ProfileKey &&
        (Rights.TryGetValue(song.Id, out var granted) || discovery?.TryGetValue(song.Id, out granted) == true) ? granted : song.Online;
    internal bool Allowed(Song song) => song.File != null || song.QQ || (song.Cloud && Status(song) != false);
    internal bool Confirmed(Song song) => song.File != null || (song.Cloud && Status(song) == true);
    internal bool Added(Song item) => item.Cloud && item.Online == false && item.File == null && Confirmed(item);
    internal int Extra(MusicLibrary library) => library.Lists.SelectMany(m => m.Songs).Where(x => x.Cloud && x.Online == false && x.File == null && Confirmed(x)).Select(x => x.Id).Distinct().Count();
    // An old request completing after sign-out or an overlapping refresh must never
    // repopulate the overlay. A network failure leaves existing rights alone.
    internal async Task<AccessUpdate> Refresh(IAccountRights provider, MusicLibrary library, bool justVerified,
        IProgress<(int, int)>? progress, CancellationToken ct, bool incremental = false)
    {
        var account = Session ?? throw new InvalidOperationException();
        long version = ++generation;
        void CheckCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (Session != account || version != generation) throw new OperationCanceledException();
        }

        if (!justVerified)
        {
            var signedIn = await account.Verify(ct);
            CheckCurrent();
            if (!signedIn) return new(true, 0, 0, null);
        }
        CheckCurrent();
        var tracks = library.Lists.SelectMany(x => x.Songs).Concat(library.Liked).Concat(library.Recent).Concat(library.Queue).ToArray();
        // Authorization is session-scoped. A different account must never inherit a cached grant.
        if (profile != account.ProfileKey)
        {
            Rights = new Dictionary<string, bool>();
            discovery = null;
            profile = account.ProfileKey;
            Hearts.Bind(account);
            nextFullCheck = 0;
        }
        var eligible = tracks.Where(x => x.Cloud && NetEaseProvider.ValidId(x.Id)).DistinctBy(x => x.Id).ToArray();
        bool reuse = incremental && !NeedsCheck;
        var missing = reuse ? eligible.Where(x => !Rights.ContainsKey(x.Id)).ToArray() : eligible;
        var rights = missing.Length == 0 ? new Dictionary<string, bool>() :
            await provider.Rights(account, missing, progress, ct);
        CheckCurrent();
        if (!account.Verified) return new(true, 0, 0, null);
        var overlay = new Dictionary<string, bool>();
        foreach (var song in eligible)
            if (rights.TryGetValue(song.Id, out var allowed) || reuse && Rights.TryGetValue(song.Id, out allowed))
                overlay[song.Id] = allowed;
        Rights = overlay;
        if (!reuse) nextFullCheck = Environment.TickCount64 + 30 * 60 * 1000;
        return new(false, overlay.Count, Extra(library), tracks.FirstOrDefault(Added));
    }

    internal MusicAccount? Set(MusicAccount? account, IReadOnlyDictionary<string, bool>? rights = null)
    {
        if (account != null && !account.Verified) throw new InvalidOperationException();
        generation++;
        var prior = Session;
        discovery = null;
        profile = account?.ProfileKey ?? "";
        nextFullCheck = 0;
        Hearts.Bind(account);
        Session = account; Rights = rights ?? new Dictionary<string, bool>();
        return prior;
    }
}

internal readonly record struct AccessUpdate(bool Expired, int Count, int Extra, Song? Sample);
