using System.Threading;

namespace SonnyWave;

internal sealed partial class Widget
{
    // Only an explicit action may prompt for login. The two feeds never write
    // to the library by themselves. They live in the active account's memory.
    internal const int BrowseDaily = UiKey.Daily, PlayDaily = UiKey.PlayDaily, BrowsePicks = UiKey.Suggestions,
        RefreshPicks = UiKey.Refresh, SavePick = UiKey.SavePick;
    internal Func<DateOnly> RecommendationDay = () =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
    internal Func<MixList, CancellationToken, Task<MixList>> LoadSuggestedList =
        (item, token) => MusicSources.Shared.Read(item.Page, token);
    readonly Dictionary<string, MixList> pickedLists = new();
    readonly Dictionary<string, (long At, Dictionary<string, bool> Decisions)> recentChecks = new();
    MusicAccount? recommendationsOwner;
    string recommendationsProfile = "";
    DateOnly dailyDate, picksDate;
    long dailyVersion;
    MixList? daily;
    CancellationTokenSource? recommendJob;
    (int Key, int Revision, int Selection)? afterLogin;

    internal void CancelRecommendations()
    {
        if (afterLogin != null && Drawer.Status == "登录网易云后自动继续") Drawer.Status = "";
        afterLogin = null;
        var pending = recommendJob;
        recommendJob = null;
        if (pending != null) pending.Cancel();
        if (Drawer.LoadingPick == 0) return;
        Drawer.LoadingPick = 0;
        Drawer.Revision++;
        if (!closed) Wake();
    }

    internal void RecommendationAccountChanged()
    {
        var session = P.Access.SignedIn ? P.Access.Session : null;
        if (session == recommendationsOwner && recommendationsProfile == (session?.ProfileKey ?? "")) return;
        if (recommendationsOwner != null || session == null) CancelRecommendations();
        recommendationsOwner = session;
        recommendationsProfile = session?.ProfileKey ?? "";
        P.Access.DiscoveryRights(null);
        var s = Drawer;
        if (s.Recommended) s.Select();
        if (s.TodayKey != null) listPositions.Remove(s.TodayKey);
        foreach (var item in s.Suggestions)
        {
            var key = LibraryViewModel.Key(item);
            s.Covers.Remove(key); retryCovers.Remove(key);
            if (!s.Library.Lists.Any(x => LibraryViewModel.Key(x) == key)) listPositions.Remove(key);
        }
        firstCover = -1;
        pickedLists.Clear(); recentChecks.Clear(); s.Suggestions = []; s.PicksScroll = 0;
        daily = null; s.TodayKey = null;
        dailyDate = picksDate = default;
        s.Revision++;
    }

    internal Task ContinueRecommendations()
    {
        var request = afterLogin;
        afterLogin = null;
        if (closed || request == null || !Drawer.Open || !P.Access.SignedIn ||
            request.Value.Revision != importRevision || request.Value.Selection != Drawer.SelectionVersion)
            return Task.CompletedTask;
        return Discover(request.Value.Key);
    }

    async Task KeepPick()
    {
        var s = Drawer;
        if (s.Tab != 5 || s.List == null) return;
        if (s.StoredPick is { } saved) { s.Select(0, saved); Wake(); return; }
        var item = s.List;
        if (!NetEaseProvider.ValidId(item.Id)) return;
        if (item.Total > item.Songs.Count) { Hint("曲目还不完整，刷新后再加入"); return; }
        if (await TryChangeLibrary(copy =>
        {
            if (copy.Lists.Any(x => x.Service == item.Service && x.Id == item.Id)) throw new InvalidDataException();
            copy.Put(item);
        }))
        {
            InvalidateCover(item);
            Hint("已加入我的音乐库");
        }
        Wake();
    }

    async Task PlayMix(MixList mix)
    {
        if (!P.Linked && Drawer.PlayingList == LibraryViewModel.Key(mix)) { await P.Toggle(); return; }
        int first = mix.Songs.FindIndex(P.CanPlay);
        if (first < 0 && mix.Service == MusicServices.Net && !P.Access.SignedIn && mix.Songs.Count > 0)
        { RequestNetEaseSong(mix.Songs, 0); return; }
        if (first < 0) { Hint("当前没有可播的歌曲"); return; }
        ++importRevision;
        await PlaySelection(mix.Songs, first, mix, resumeList: true);
    }

    internal async Task Discover(int key, MixList? selected = null)
    {
        var s = Drawer;
        if (closed) return;
        bool cancel = recommendJob != null && (key == RefreshPicks || s.LoadingPick == key);
        CancelRecommendations();
        s.Status = "";
        if (cancel) return;
        if (key == SavePick) { await KeepPick(); return; }
        bool force = key == RefreshPicks;
        bool songs = key is BrowseDaily or PlayDaily || force && s.Tab == 6;
        bool collection = key == BrowsePicks || force && s.Picks;
        if (!songs && !collection && selected == null) selected = s.List;
        bool play = key == PlayDaily || UiKey.IsExtra(key);
        if (!songs && !collection && (selected == null || selected.Service != MusicServices.Net ||
            !NetEaseProvider.ValidId(selected.Id))) return;
        pendingNetEase = null;
        RecommendationAccountChanged();
        int revision = ++importRevision;
        if (!P.Access.SignedIn || P.Access.Session is not { } account)
        {
            int resume = songs ? (play ? PlayDaily : BrowseDaily) : BrowsePicks;
            afterLogin = (resume, revision, s.SelectionVersion);
            s.Status = "登录网易云后自动继续";
            if (!test) ShowAccount();
            Wake(); return;
        }
        var day = RecommendationDay();
        if (play && !P.Linked && s.PlayingList != null &&
            (songs ? day == dailyDate && s.PlayingList == s.TodayKey :
            selected != null && s.PlayingList == LibraryViewModel.Key(selected)))
        {
            await P.Toggle(); return;
        }
        string identity = account.ProfileKey;
        int view = s.SelectionVersion;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        recommendJob = job;
        job.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = job.Token;
        bool Current() => !closed && recommendJob == job && importRevision == revision &&
            s.SelectionVersion == view && P.Access.Session == account;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current() || !account.Verified || account.ProfileKey != identity) throw new OperationCanceledException();
        }
        void Finish()
        {
            if (recommendJob != job) return;
            recommendJob = null; s.LoadingPick = 0; s.Revision++;
            if (!closed) Wake();
        }
        var provider = MusicSources.Shared.NetEase;
        s.LoadingPick = key; s.Revision++; Wake();
        try
        {
            if (collection)
            {
                if (force || picksDate != day || s.Suggestions.Count == 0)
                {
                    var incoming = await provider.Picks(account, ct);
                    Check();
                    foreach (var prior in pickedLists.Values) recentChecks.Remove(LibraryViewModel.Key(prior));
                    pickedLists.Clear();
                    s.Suggestions = incoming;
                    picksDate = day; s.PicksScroll = 0; s.Scroll = s.Target = 0;
                    firstCover = -1;
                }
                s.Select(5);
                return;
            }

            MixList item;
            if (songs)
            {
                if (!force && dailyDate == day && daily != null) item = daily;
                else
                {
                    var fresh = await provider.Daily(account, day, ct);
                    // Two accounts can have a different selection on the same day.
                    // Keep an existing queue separate without putting a user ID in its key.
                    item = dailyDate == day && daily != null && daily.Songs.SequenceEqual(fresh.Songs)
                        ? daily : fresh with { Id = $"{fresh.Id}:{++dailyVersion}" };
                }
            }
            else
            {
                var header = selected!;
                item = !force && picksDate == day && pickedLists.TryGetValue(header.Id, out var prior)
                    ? prior : await LoadSuggestedList(header, ct);
                if (item.Service != MusicServices.Net || item.Id != header.Id || item.Songs.Count == 0)
                    throw new InvalidDataException();
            }
            Check();
            // Public availability and individual account decisions stay separate.
            var local = new MusicLibrary { Local = s.Library.Local.ToList() };
            var matched = await Task.Run(() => local.Match(item), ct);
            Check();
            var listKey = LibraryViewModel.Key(item);
            if (force || !recentChecks.TryGetValue(listKey, out var rights) ||
                Environment.TickCount64 - rights.At > 5 * 60 * 1000)
            {
                var decisions = await provider.Rights(account, matched.Songs, null, ct);
                Check();
                rights = (Environment.TickCount64, decisions);
                recentChecks[listKey] = rights;
            }
            P.Access.DiscoveryRights(account, rights.Decisions, P.Queue?.Original);
            if (songs)
            {
                if (item != daily && s.TodayKey != null)
                {
                    listPositions.Remove(s.TodayKey); recentChecks.Remove(s.TodayKey);
                }
                daily = item; dailyDate = day; s.TodayKey = LibraryViewModel.Key(item);
            }
            else
            {
                if (pickedLists.Count >= 8 && !pickedLists.ContainsKey(item.Id))
                {
                    var oldest = pickedLists.Values.First();
                    pickedLists.Remove(oldest.Id);
                    recentChecks.Remove(LibraryViewModel.Key(oldest));
                }
                pickedLists[item.Id] = item;
            }
            if (!play) s.Select(songs ? 6 : 5, matched);
            if (force || P.Access.Hearts.RefreshOnOpen) _ = RefreshHearts(true);
            else PublishHearts();
            if (!play) return;
            Finish();
            await PlayMix(matched);
        }
        catch (UnauthorizedAccessException) when (Current())
        {
            if (!account.Verified || account.ProfileKey != identity)
            {
                if (!account.Verified && !test) await SignOut("网易云登录已失效，请重新登录", expired: true);
                else if (account.Verified)
                {
                    P.Access.Set(account);
                    SessionChanged();
                    if (!test) _ = RefreshAccount(true, quiet: true);
                }
                else RecommendationAccountChanged();
            }
            if (!account.Verified && !closed && s.Open && !test)
            {
                s.Status = "登录网易云后自动继续";
                afterLogin = (songs ? play ? PlayDaily : BrowseDaily : BrowsePicks, importRevision, s.SelectionVersion);
                ShowAccount();
            }
            else Hint("网易云暂未提供推荐，请稍后刷新", 4);
        }
        catch (Exception) when (!Current()) { }
        catch (Exception e)
        {
            string message = e is OperationCanceledException ? "读取超时，请重试" :
                e is InvalidDataException && e.Message.StartsWith("暂无推荐") ? "暂无推荐歌单" :
                e is InvalidDataException && e.Message.StartsWith("今天还") ? "今天还没有推荐歌曲" :
                "网易云暂时无法加载，请重试";
            Hint(message, 4);
            if (s.Home) s.Status = message;
        }
        finally { Finish(); }
    }
}
