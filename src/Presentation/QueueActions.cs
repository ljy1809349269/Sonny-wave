namespace SonnyWave;

internal sealed partial class Widget
{
    SongQueue? lastQueue;
    DeferredSelection? lastDeferred;
    int lastQueueVersion = -1, lastSelection = -1;
    int queueWrite;
    bool startingQueue;

    bool RestoreSelection()
    {
        var saved = Drawer.Library.Queue;
        startingQueue = true;
        try
        {
            if (saved.Count != 0 && !S.QueueCleared && P.RestoreQueue(saved, S.QueueIndex, S.QueueTime))
            {
                lastQueue = P.Queue; lastDeferred = P.Deferred;
                lastQueueVersion = lastQueue?.Revision ?? -1; lastSelection = lastQueue?.SourceIndex ?? P.Index;
                return true;
            }
            if (S.QueueCleared || P.Files.Count > 0 && S.CloudSong == null) return false;
            return P.Cue(Drawer.Library, S.CloudSong);
        }
        finally { startingQueue = false; }
    }

    void QueueChanged()
    {
        var queue = P.Queue;
        if (Drawer.PlayingList != queue?.ListKey)
        {
            Drawer.PlayingList = queue?.ListKey;
            Drawer.Revision++;
        }
        bool contents = P.Deferred != lastDeferred || queue != lastQueue || queue != null && queue.Revision != lastQueueVersion;
        if (contents && Drawer.IsQueue && Drawer.Confirm)
        {
            Drawer.Confirm = false;
            Drawer.Status = "队列已更新，请重新确认";
        }
        bool selected = lastSelection != (queue?.SourceIndex ?? P.Index);
        if (Drawer.IsQueue && (contents || selected || Drawer.ActiveIndex != P.QueuePosition || Drawer.QueueItems.Count != (P.CloudQueue?.Count ?? P.Files.Count)))
            RefreshQueue();
        if (startingQueue || restoringSnapshot) return;
        if (P.Busy && queue == null && P.Files.Count > 0) return;
        if (P.Linked && !contents) return;
        if (queue != null || P.Deferred != null || P.Files.Count != 0) S.QueueCleared = false;
        if (!contents && !selected) return;
        lastDeferred = P.Deferred;
        lastQueue = queue;
        lastQueueVersion = queue?.Revision ?? -1;
        lastSelection = queue?.SourceIndex ?? P.Index;
        if (contents && P.Linked)
        {
            S.QueueIndex = queue?.SourceIndex ?? 0;
            if (queue == null) { S.QueueTime = 0; S.CloudSong = null; }
        }
        if (contents && !libraryReadOnly) _ = StoreQueue((P.Deferred?.Songs ?? queue?.Original)?.ToList() ?? [], ++queueWrite);
        if (!P.Busy && !restoringLink && servicesStarted) Save();
    }

    async Task StoreQueue(List<Song> songs, int version)
    {
        if (!await TryChangeLibrary(library => library.Queue = songs) && version == queueWrite)
        {
            lastQueueVersion = -1;
            if (!closed) Hint("队列暂未保存 · 请检查存储空间");
        }
    }

    void RefreshQueue()
    {
        var s = Drawer;
        s.WaitingForRights = P.WaitingForRights;
        s.ActiveIndex = P.QueuePosition;
        s.Shuffle = P.Shuffle; s.Repeat = P.Repeat;
        s.QueueItems = P.QueueView(s.Library).ToList();
        if (s.IsQueue) s.Refilter();
    }

    internal void OpenQueue()
    {
        CancelRecommendations();
        RefreshQueue();
        Drawer.Select(4);
        if (!Drawer.Open) ToggleLibrary();
        Drawer.Locate(Drawer.ActiveIndex);
        if ((uint)Drawer.ActiveIndex < Drawer.Count) Drawer.KeyboardRow = Drawer.ActiveIndex;
        Wake();
    }

    internal void SetOrder(int order)
    {
        options.SetOrder(order);
        Drawer.Shuffle = P.Shuffle; Drawer.Repeat = P.Repeat; Drawer.Revision++;
        if (Drawer.Open && Drawer.IsQueue)
        {
            Drawer.Confirm = false;
            Drawer.Status = P.Shuffle ? "已开启随机播放" : P.Repeat ? "已开启单曲循环" : "已恢复顺序播放";
        }
        preferences?.RefreshPlayback();
        Save(); Wake();
    }

    internal void LocateCurrent()
    {
        var s = Drawer;
        if (s.IsQueue && s.Count == 0)
        {
            s.Status = P.WaitingForRights ? "待登录后恢复原队列" : "队列为空，先从音乐库添加歌曲";
            Wake(); return;
        }
        var position = TrackPosition.From(P);
        int Selected() => s.CanToggle(position.SourceIndex, position) ? position.SourceIndex : s.Tracks.FindIndex(F.Player.IsCurrent);
        int index = s.IsQueue ? P.QueuePosition : s.Catalog ? -1 : Selected();
        if (index < 0 && !s.Catalog && !s.IsQueue && (s.Filter.Length != 0 || s.AddedOnly || s.AvailableOnly))
        {
            s.Filter = ""; s.AvailableOnly = s.AddedOnly = false; s.Refilter();
            index = Selected();
        }
        if (index < 0)
        {
            if (P.Files.Count > 0 || P.Queue != null || P.Deferred != null) OpenQueue();
            else s.Status = "当前没有队列歌曲";
        }
        else
        {
            s.Locate(index);
            s.KeyboardRow = index;
            if (s.IsQueue) s.Status = $"已定位到第 {index + 1} 首";
            else Hint($"已定位到第 {index + 1} 首");
        }
        Wake();
    }

    internal void AddToQueue(Song song, bool next)
    {
        if (!P.CanPlay(song)) { Hint(song.Cloud ? "这首歌尚未取得播放权限" : "请先匹配本地文件"); return; }
        P.Enqueue(Drawer.Library, song, next);
        QueueChanged(); RefreshQueue(); Save();
        Hint(next ? "已设为下一首" : "已加入队列");
    }

    internal async Task EditQueue(int index, int? where)
    {
        if (where.HasValue) P.MoveQueue(Drawer.Library, index, where.Value);
        else
        {
            if ((P.CloudQueue?.Count ?? P.Files.Count) == 1) S.QueueCleared = true;
            await P.RemoveQueue(Drawer.Library, index);
        }
        if (closed) return;
        QueueChanged(); RefreshQueue(); Save();
        if (where.HasValue) Drawer.Locate(where.Value);
        Wake();
    }

    internal void EmptyQueue()
    {
        S.QueueCleared = true;
        Drawer.Confirm = false;
        P.ClearQueue(); QueueChanged(); RefreshQueue();
        Save(); Wake();
    }

    void SongMenu(int index, bool keyboard = false)
    {
        if (TrackMenu(index) is { } menu) OpenMenu(menu, keyboard);
    }
    internal GlassMenu? TrackMenu(int index)
    {
        var s = Drawer;
        if (s.Catalog || index < 0 || index >= s.Tracks.Count) return null;
        var song = s.Tracks[index];
        var menu = NewMenu(s.IsQueue ? "播放队列" : "歌曲操作");
        void Add(string label, Action action, string icon = "", string shortcut = "")
        {
            var original = s.List;
            int selection = s.SelectionVersion;
            menu.Add(menu, label, () =>
            {
                if (s.SelectionVersion != selection || s.List != original || index >= s.Tracks.Count || s.Tracks[index] != song)
                { Hint("列表已更新，请重新选择"); return; }
                action();
            }, shortcut, icon: icon);
        }
        if (P.CanPlay(song))
        {
            bool current = s.CanToggle(index, TrackPosition.From(P));
            bool cancel = current && P.Busy, pause = current && P.Playing;
            Add(cancel ? "取消加载" : pause ? "暂停" : "播放", () => _ = LibraryClick(UiKey.Row(index)),
                cancel ? "\uE711" : pause ? "\uE769" : "\uE768", "Enter");
            Add("下一首播放", () => AddToQueue(song, true), "\uE893");
            Add("添加到队列", () => AddToQueue(song, false), "\uE710");
        }
        else if (song.Cloud)
            Add(P.Access.SignedIn ? "刷新播放权限" : "登录网易云音乐",
                () => { if (P.Access.SignedIn) _ = RefreshAccount(); else ShowAccount(); }, "\uE77B");
        else if (s.Net && song.File == null && (!s.ReadOnly || s.Recommended))
            Add(s.Recommended ? "刷新推荐" : "更新歌单…", () => _ = LibraryClick(s.Recommended ? UiKey.Refresh : UiKey.Update), "\uE895", "Enter");
        else
        {
            if (!s.ReadOnly) Add("匹配本地文件夹…", () => _ = LibraryClick(UiKey.MatchFolder), "\uE8B7");
            if (s.List != null && song.File == null)
                Add("前往原平台 ↗", () => Visit(s.List.SongPage(song)), "\uE8A7");
        }
        if (!s.ReadOnly && song.HasSource)
        {
            var hearts = P.Access.Hearts;
            var owner = hearts.Identity;
            bool liked = s.Liked(song), verifyOnly = hearts.For(song) && !hearts.Loaded;
            bool pending = s.HeartBusy(song);
            Add(s.HeartMenu(song), () =>
            {
                if (pending) { Hint("请刷新后查看这首歌的红心"); return; }
                if (verifyOnly) { _ = ManualHeartRefresh(); return; }
                if (owner != hearts.Identity || s.Liked(song) != liked)
                { Hint("收藏状态已更新，请重新选择"); return; }
                _ = LibraryClick(UiKey.Extra(index));
            }, "\uEB51", "Ctrl + H");
            if (hearts.For(song))
            {
                if (!verifyOnly) Add("刷新网易云红心", () => _ = ManualHeartRefresh(), "\uE72C");
                Add("官网核对红心…", () => ReviewHeart(song, owner), "\uE8A7");
                if (s.Library.Liked.Any(x => x.SameFavorite(song)))
                    Add("仅从本机收藏移除", () => _ = LocalHeart(song, false), "\uE738");
            }
        }
        if (s.IsQueue)
        {
            menu.Divide();
            if (index > 0) Add("移到最前", () => _ = EditQueue(index, 0), "\uE74A");
            if (index > 0) Add("上移", () => _ = EditQueue(index, index - 1), "\uE74A", "Ctrl + ↑");
            if (index + 1 < s.Count) Add("下移", () => _ = EditQueue(index, index + 1), "\uE74B", "Ctrl + ↓");
            Add("从队列移除", () => _ = EditQueue(index, null), "\uE738");
        }
        else Add("打开播放队列", OpenQueue, "\uE8FD", "Q");
        return menu;
    }

    void SortMenu() => OpenMenu(BuildSortMenu());
    internal GlassMenu BuildSortMenu()
    {
        string[] labels = ["歌单原序", "歌名", "歌手", "专辑", "添加时间"];
        var menu = NewMenu("歌单排序");
        var s = Drawer;
        int selection = s.SelectionVersion;
        for (int i = 0; i < labels.Length; i++)
        {
            var order = (SongSort)i;
            bool current = order == s.Sort;
            menu.Add(menu, labels[i], () =>
            {
                if (selection != s.SelectionVersion) { Hint("列表已更新，请重新选择"); return; }
                s.Remember();
                s.Descending = order != SongSort.Original && (current ? !s.Descending : order == SongSort.Added);
                s.Sort = order; s.Target = s.Scroll = 0; s.Refilter();
                if (order == SongSort.Added && s.Tracks.All(x => x.AddedAt == 0)) Hint("平台未提供时间 · 保留原序");
                Wake();
            }, current && i > 0 ? s.Descending ? "降序  ↓" : "升序  ↑" : "", current);
        }
        return menu;
    }
}
