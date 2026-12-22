using System.Threading;

namespace SonnyWave;

internal sealed partial class Widget
{
    CancellationTokenSource? heartTitles;
    internal Action<Song, bool>? ReviewHeartPage;
    bool reviewingHeartPage;
    void ReviewHeart(Song track, object? owner)
    {
        var hearts = P.Access.Hearts;
        if (closed || owner == null || owner != hearts.Identity || !hearts.For(track) || ReviewHeartPage == null)
        { Hint("请先核对网易云登录"); return; }
        if (hearts.Writing) { Hint("正在同步红心，请稍候"); return; }
        ReviewHeartPage(track, hearts.Has(track.Id));
    }
    internal Func<string[],CancellationToken,Task<List<Song>>>? LoadHeartTitles;

    void PublishHearts()
    {
        var s = Drawer;
        var known = s.Library.Liked.Concat(s.List?.Songs ?? [])
            .Concat(s.Library.Queue).Concat(s.QueueItems).Concat(s.Library.Recent)
            .Concat(s.Library.Lists.SelectMany(list => list.Songs));
        s.UpdateHeartRows(known);
        Wake();
    }

    internal async Task RefreshHearts(bool force = false)
    {
        var hearts = P.Access.Hearts;
        var owner = hearts.Identity;
        if (closed || owner == null || !force && !hearts.Due) return;
        if (hearts.Reading) return;
        var refreshHearts = hearts.Refresh(force, lifetime.Token);
        Drawer.Revision++;
        Wake();
        await refreshHearts;
        if (closed || owner != hearts.Identity) return;
        PublishHearts();
        if (Drawer is { Tab:2, Open:true } && hearts.Missing > 0)
            await ResolveHeartTitles();
    }

    internal async Task ManualHeartRefresh()
    {
        var hearts = P.Access.Hearts;
        var owner = hearts.Identity;
        if (owner == null) { Hint("请重新核对网易云登录"); return; }
        if (hearts.Reading || hearts.Writing) { Hint("正在同步网易云红心"); return; }
        await RefreshHearts(true);
        if (closed || owner != hearts.Identity) return;
        Hint(hearts.Error.Length != 0 ? hearts.Error : hearts.Missing > 0 && Drawer.Tab == 2 ?
            $"已同步红心，{hearts.Missing} 首曲目信息待补全" : $"已核对网易云红心 · {hearts.Count:N0} 首", 3);
    }

    async Task ResolveHeartTitles()
    {
        var hearts = P.Access.Hearts;
        var owner = hearts.Identity;
        if (closed || owner == null || hearts.Missing == 0 || test && LoadHeartTitles == null) return;
        heartTitles?.Cancel();
        using var task = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        heartTitles = task;
        task.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var selection = Drawer.SelectionVersion;
            var lookup = LoadHeartTitles ?? MusicSources.Shared.NetEase.HeartTitles;
            await hearts.FillMissing((ids, token) =>
            {
                if (Drawer.SelectionVersion != selection || !Drawer.Open || Drawer.Tab != 2)
                    throw new OperationCanceledException();
                return lookup(ids, token);
            }, task.Token, () =>
            {
                if (!closed && heartTitles == task && Drawer.SelectionVersion == selection && Drawer.Open && Drawer.Tab == 2)
                    PublishHearts();
            });
        }
        catch (Exception) { /* Retain all confirmed hearts, even when public metadata is unavailable. */ }
        finally
        {
            if (heartTitles == task)
            {
                heartTitles = null;
                if (!closed && owner == hearts.Identity) PublishHearts();
            }
        }
    }

    internal async Task ChangeHeart(Song track, bool wanted)
    {
        var s = Drawer;
        if (closed || s.ReadOnly || restoringSnapshot || !track.HasSource) return;
        var hearts = P.Access.Hearts;
        if (hearts.For(track))
        {
            if (reviewingHeartPage) { Hint("请先完成官网核对"); return; }
            // The three dots mean "check status", never consent to an edit.
            if (!hearts.Loaded) { await ManualHeartRefresh(); return; }
            var owner = hearts.Identity;
            var change = hearts.Change(track, wanted, lifetime.Token);
            s.Revision++;
            Wake();
            var message = await change;
            if (closed || owner != hearts.Identity) return;
            PublishHearts();
            if (message != null)
            {
                if (message != hearts.Error) Hint(message, 2.4);
                else Hint(message.Split('，')[0] + " · 右键可核对", 5);
            }
            return;
        }
        // Never silently convert a signed-in NetEase action into a local edit.
        if (track.Cloud && P.Access.SignedIn)
        {
            Hint("请重新核对网易云账号和曲目信息");
            return;
        }
        await LocalHeart(track, wanted);
    }

    async Task LocalHeart(Song track, bool wanted)
    {
        var s = Drawer;
        if (closed || s.ReadOnly || restoringSnapshot) return;
        var selected = s.KeyboardRow;
        if (!await TryChangeLibrary(library =>
        {
            if (wanted)
            {
                if (!library.Liked.Any(item => item.SameFavorite(track))) library.Liked.Insert(0, track);
            }
            else library.Liked.RemoveAll(item => item.SameFavorite(track));
        })) return;
        if (P.Access.Hearts.Connected) PublishHearts();
        s.Refilter();
        if ((uint)selected < s.Count && !s.Catalog && s.Tracks[selected] == track) s.KeyboardRow = selected;
        if (track.Cloud) Hint(wanted ? "已收藏到本机，未上传网易云" : "仅从本机收藏移除");
        Wake();
    }
}
