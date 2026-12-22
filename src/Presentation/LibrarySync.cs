using System.Threading;
using System.Windows.Threading;

namespace SonnyWave;

internal sealed partial class Widget
{
    readonly DispatcherTimer autoUpdate = new() { Interval = TimeSpan.FromHours(6) };
    CancellationTokenSource? synchronizing;
    internal string SyncMessage { get; private set; } = "";
    internal Action? SyncUI;
    readonly HashSet<string> pendingCovers = [];
    readonly Dictionary<string, long> retryCovers = [];
    int firstCover = -1;
    bool showingPicks;

    internal void UpdateAutoSync(bool enabled)
    {
        S.AutoSync = enabled;
        autoUpdate.IsEnabled = enabled && !test && !closed;
        if (!enabled) synchronizing?.Cancel();
        else if (!test) _ = SyncLists(false);
        Save();
    }

    // Background sync does not take over the displayed list, reorder the library or
    // authorize removals. A partial or destructive update goes through manual preview.
    internal async Task SyncLists(bool manual, Func<MixList, CancellationToken, Task<ImportReview>>? load = null)
    {
        if (synchronizing != null || libraryReadOnly || closed || !manual && !S.AutoSync) return;
        using var job = synchronizing = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        int updated = 0, review = 0, errors = 0;
        var s = Drawer;
        long cutoff = DateTimeOffset.UtcNow.AddHours(-6).ToUnixTimeSeconds();
        var candidates = s.Library.Lists.Where(x => manual || x.Updated < cutoff).ToArray();
        try
        {
            foreach (var item in candidates)
            {
                if (closed || job.IsCancellationRequested) return;
                if (!NetworkRecovery.Online && load == null) { errors++; break; }
                SyncMessage = $"正在检查 {updated + review + errors + 1} / {candidates.Length} 份歌单…";
                SyncUI?.Invoke();
                try
                {
                    var result = load == null ? await ReviewList(item.Page, job.Token) : await load(item, job.Token);
                    if (job.IsCancellationRequested) return;
                    if (result.Protected || result.Removed != 0 || result.Previous != item || result.Incoming.Songs.Count == 0)
                    { review++; continue; }
                    var incoming = result.Incoming;
                    MixList? next = null;
                    await ChangeLibrary(snapshot =>
                    {
                        job.Token.ThrowIfCancellationRequested();
                        int at = snapshot.Lists.IndexOf(item);
                        if (at < 0) throw new InvalidDataException();
                        next = snapshot.Match(incoming) with { Updated = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                        snapshot.Lists[at] = next;
                    });
                    if (closed) return;
                    updated++;
                    if (s.List == item)
                    {
                        var anchor = s.Tracks.ElementAtOrDefault((int)(s.Target / Shelf.Row));
                        s.List = next;
                        s.Refilter();
                        int pos = anchor == null ? -1 : s.Tracks.FindIndex(x => x.Same(anchor) || x.Id.Length > 0 && x.Id == anchor.Id);
                        if (pos >= 0) s.Target = s.Scroll = Min(s.Limit, pos * Shelf.Row);
                    }
                    InvalidateCover(item);
                    Wake();
                }
                catch (OperationCanceledException) when (job.IsCancellationRequested) { return; }
                catch { errors++; events.Record(AppEvent.SyncFailed); }
            }
            if (!closed && updated > 0 && P.Access.SignedIn) _ = RefreshAccount(incremental: true, quiet: true);
        }
        finally
        {
            synchronizing = null;
            SyncMessage = job.IsCancellationRequested ? "已停止自动同步" :
                $"已检查 {updated} 份" + (review > 0 ? $" · {review} 份需手动预览" : "") + (errors > 0 ? $" · {errors} 份待重试" : "");
            if (!closed) SyncUI?.Invoke();
        }
    }

    void InvalidateCover(MixList item)
    {
        var key = LibraryViewModel.Key(item);
        Drawer.Covers.Remove(key); retryCovers.Remove(key);
        firstCover = -1;
        Drawer.Revision++;
    }

    void RefreshThumbnails()
    {
        var s = Drawer;
        if (!s.Open || !s.Catalog) { firstCover = -1; return; }
        int row = (int)(s.Scroll / s.RowHeight);
        if (row == firstCover && showingPicks == s.Picks) return;
        showingPicks = s.Picks;
        firstCover = row;
        var visible = s.CatalogItems.Skip(row).Take(6).ToArray();
        foreach (var key in s.Covers.Keys.Where(k => !visible.Any(list => LibraryViewModel.Key(list) == k)).ToArray())
            s.Covers.Remove(key);
        foreach (var item in visible)
        {
            var key = LibraryViewModel.Key(item);
            if (s.Covers.ContainsKey(key) || retryCovers.GetValueOrDefault(key) > Environment.TickCount64 || !pendingCovers.Add(key)) continue;
            _ = PullCover(item, key);
        }
    }

    async Task PullCover(MixList item, string key)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var image = await MusicSources.Shared.NetEase.Thumbnail(item, stop.Token);
            if (closed || stop.IsCancellationRequested) return;
            if (image == null) { retryCovers[key] = Environment.TickCount64 + 60000; return; }
            if (!Drawer.Open || !Drawer.Catalog || !Drawer.CatalogItems.Skip(firstCover).Take(6).Contains(item)) return;
            Drawer.Covers[key] = image;
            Drawer.Revision++; Wake();
        }
        finally { pendingCovers.Remove(key); }
    }
}
