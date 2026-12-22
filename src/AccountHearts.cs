using System.Threading;

namespace SonnyWave;

// A complete snapshot lives in the signed-in session only. None of this state
// is serialized to the shared SQLite library, preferences or backup archive.
internal sealed class AccountHearts
{
    sealed class Session(MusicAccount account)
    {
        internal readonly MusicAccount Account = account;
        internal readonly string Profile = account.ProfileKey;
        internal readonly CancellationTokenSource Closed = new();
        internal readonly SemaphoreSlim Gate = new(1,1);
        internal readonly HashSet<string> Pending = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Song> Details = new(StringComparer.Ordinal);
        internal HashSet<string>? Ids;
        internal string[] Order = [];
        internal long LastRead, NextRead;
        internal bool Reading;
        internal string Error = "";
        internal bool Current => !Closed.IsCancellationRequested && Account.Verified &&
            !Account.Disposed && Profile.Length > 0 && Account.ProfileKey == Profile;
        internal void Check(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!Current) throw new OperationCanceledException();
        }
        internal async Task Read(CancellationToken ct)
        {
            Check(ct);
            var ids = await Account.Hearts(new(Profile), ct);
            Check(ct);
            // A single anomalous empty response must not blank a populated view.
            // Re-read once, never post anything to reconcile a discrepancy.
            if (ids.Length == 0 && Order.Length > 0)
            {
                ids = await Account.Hearts(new(Profile), ct);
                Check(ct);
            }
            Order = ids;
            Ids = new(ids, StringComparer.Ordinal);
            foreach (string removed in Details.Keys.Where(k => !Ids.Contains(k)).ToArray()) Details.Remove(removed);
            LastRead = Environment.TickCount64;
            NextRead = LastRead + 60000;
            Error = "";
        }
    }

    Session? state;
    Session? Live => state is { Current: true } s ? s : null;
    internal object? Identity => Live;
    internal bool Connected => Live != null;
    internal bool Loaded => Live?.Ids != null;
    internal bool Writing => Live is { Pending.Count: > 0 };
    internal bool Reading => Live?.Reading == true;
    internal string Error => Live?.Error ?? "";
    internal bool RefreshOnOpen => Due || Live is { Reading:false, Pending.Count:0, Error.Length:0 } s &&
        Environment.TickCount64 - s.LastRead > 6000;
    internal bool Due => Live is { Reading:false, Pending.Count:0 } s && Environment.TickCount64 >= s.NextRead;
    internal bool Has(string id) => Live?.Ids?.Contains(id) == true;
    internal bool Pending(string id) => Live?.Pending.Contains(id) == true;
    internal int Count => Live?.Order.Length ?? 0;
    internal int Missing => Live is { } s ? s.Order.Length - s.Details.Count : 0;
    internal bool For(Song track) => Connected && track.Cloud && NetEaseProvider.ValidId(track.Id);

    internal void Bind(MusicAccount? account)
    {
        if (account != null && Live?.Account == account) return;
        var old = state;
        state = account?.Verified == true && NetEaseProvider.ValidId(account.ProfileKey) ? new Session(account) : null;
        old?.Closed.Cancel();
        old?.Closed.Dispose();
    }

    internal List<Song> Combine(List<Song> local, IEnumerable<Song> known)
    {
        if (Live is not { Ids: { } ids } s || ids.Count == 0) return local;
        foreach (var item in known)
        {
            if (!item.Cloud || !ids.Contains(item.Id)) continue;
            if (!s.Details.TryGetValue(item.Id, out var previous) || previous.File == null && item.File != null)
                s.Details[item.Id] = item;
        }
        var combined = new List<Song>(s.Details.Count + local.Count);
        foreach (var id in s.Order)
            if (s.Details.TryGetValue(id, out var item)) combined.Add(item);
        combined.AddRange(local.Where(song => !song.Cloud || !s.Details.ContainsKey(song.Id)));
        return combined;
    }

    // Only resolve unknown song titles when the user views their favorites.
    // A late response cannot put removed tracks into the next snapshot.
    internal async Task FillMissing(Func<string[],CancellationToken,Task<List<Song>>> read,
        CancellationToken ct, Action? progress = null)
    {
        if (Live is not { Ids: { } } s) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(s.Closed.Token,ct);
        long nextUpdate = 0;
        foreach (var batch in s.Order.Where(id => !s.Details.ContainsKey(id)).Chunk(160))
        {
            var rows = await read(batch, linked.Token);
            s.Check(linked.Token);
            foreach (var song in rows)
                if (song.Cloud && s.Ids.Contains(song.Id) && batch.Contains(song.Id)) s.Details.TryAdd(song.Id, song);
            if (progress != null && Environment.TickCount64 >= nextUpdate && s.Details.Count < s.Order.Length)
            {
                // Show the first page immediately. Avoid refiltering thousands
                // of rows for every subsequent response on a fast connection.
                nextUpdate = Environment.TickCount64 + 400;
                progress();
            }
        }
    }

    internal void ResetTitles() => Live?.Details.Clear();

    static string Failure(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "网易云登录需要重新核对",
        HeartRefused denied => denied.Notice,
        HeartControlError ui => ui.Notice,
        _ => "红心同步未确认，请稍后刷新"
    };

    internal async Task Refresh(bool force, CancellationToken ct)
    {
        if (Live is not { Reading:false, Pending.Count:0 } s || !force && !Due) return;
        s.Reading = true;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct, s.Closed.Token);
        time.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await s.Gate.WaitAsync(time.Token);
            try { await s.Read(time.Token); }
            finally { s.Gate.Release(); }
        }
        catch (Exception ex)
        {
            if (!s.Current || ct.IsCancellationRequested) return;
            s.Error = Failure(ex);
            s.NextRead = Environment.TickCount64 + 60000;
        }
        finally { s.Reading = false; }
    }

    // "Like" is a target state captured from the displayed heart. Never turn
    // a late read, a retry or a double press into a second, opposite write.
    internal async Task<string?> Change(Song song, bool wanted, CancellationToken ct)
    {
        if (Live is not { Ids: not null } s || !For(song)) return "请先核对网易云红心";
        if (s.Pending.Count >= 8) return "正在同步红心，请稍候";
        if (!s.Pending.Add(song.Id)) return "正在同步这首歌的红心";
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct, s.Closed.Token);
        time.CancelAfter(TimeSpan.FromSeconds(32));
        var token = time.Token;
        try
        {
            await s.Gate.WaitAsync(token);
            try
            {
                s.Check(token);
                if (s.Error.Length != 0 || Environment.TickCount64 - s.LastRead >= 30000)
                    await s.Read(token);
                s.Check(token);
                if (s.Ids!.Contains(song.Id) != wanted)
                {
                    try { await s.Account.Hearts(new(s.Profile, song.Id, wanted), token); }
                    catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException)
                    {
                        // An ambiguous transport failure might have committed.
                        // Read back, never replay a user's write.
                        s.Check(token);
                    }
                    await s.Read(token);
                    for (int pass=0; pass < 2 && s.Ids!.Contains(song.Id) != wanted; ++pass)
                    {
                        await Task.Delay(pass == 0 ? 500 : 1400, token);
                        await s.Read(token);
                    }
                }
                s.Check(token);
                if (s.Ids!.Contains(song.Id) != wanted)
                    throw new HeartControlError(wanted ? "网易云尚未确认添加，请核对手机红心" : "网易云尚未确认取消，请核对手机红心");
                if (wanted) s.Details[song.Id] = song;
                return wanted ? "已加入网易云「我喜欢的音乐」" : "已取消网易云喜欢";
            }
            finally { s.Gate.Release(); }
        }
        catch (Exception ex)
        {
            if (!s.Current || ct.IsCancellationRequested) return null;
            s.NextRead = Environment.TickCount64 + 15000;
            return s.Error = Failure(ex);
        }
        finally { s.Pending.Remove(song.Id); }
    }
}
