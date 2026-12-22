namespace SonnyWave;

internal enum SongSort { Original, Title, Artist, Album, Added }

// Selection and filtering run only when data or filters change, never inside OnRender.
internal class LibraryViewModel
{
    public MusicLibrary Library = new();
    internal AccountAccess Access = new();
    internal Dictionary<string, double> Positions = [];
    internal readonly Dictionary<string, BitmapSource> Covers = [];
    readonly Lazy<TrackSearch> search = new();
    public bool Busy, Confirm;
    public double Scroll, Target;
    public string Status = "";
    public int Revision;
    public bool Net => List?.Service == PlaylistLinks.Net;
    public string Filter = "";
    public bool AvailableOnly, AddedOnly;
    public SongSort Sort;
    public bool Descending;
    List<Song>? filtered;
    public int Playable;
    public MixList? List;
    public int Tab;
    public int Hover = -1;
    internal int KeyboardRow = -1;
    public bool Home => List == null && Tab == 0;
    public bool IsQueue => Tab == 4;
    internal bool Picks => Tab == 5 && List == null;
    internal bool Recommended => Tab is 5 or 6;
    internal bool Catalog => Home || Picks;
    internal List<MixList> Suggestions = [];
    internal IReadOnlyList<MixList> CatalogItems => Picks ? Suggestions : Library.Lists;
    internal string? TodayKey;
    internal int LoadingPick;
    internal int SelectionVersion;
    internal double RowHeight => Home ? 48 : Row;
    internal double PicksScroll;
    internal MixList? StoredPick => Tab == 5 && List is { } pick ?
        Library.Lists.FirstOrDefault(x => x.Service == pick.Service && x.Id == pick.Id) : null;
    public List<Song> QueueItems = [];
    public int ActiveIndex = -1;
    internal string? PlayingList;
    public bool Shuffle, Repeat;
    public bool WaitingForRights;
    List<Song>? heartRows;
    object? heartOwner;
    int totalFavorites;
    internal int FavoriteCount => heartOwner != null && heartOwner == Access.Hearts.Identity ? totalFavorites : Library.Liked.Count;
    internal List<Song> Favorites => heartRows != null && heartOwner != null && heartOwner == Access.Hearts.Identity
        ? heartRows : Library.Liked;
    internal bool Liked(Song song) => Access.Hearts.For(song) ? Access.Hearts.Has(song.Id)
        : Library.Liked.Any(x => x.SameFavorite(song));
    internal bool HeartBusy(Song song) => Access.Hearts.For(song) && Access.Hearts.Pending(song.Id);
    internal string HeartMenu(Song song) => HeartBusy(song) ? "正在同步红心…" : Access.Hearts.For(song)
        ? !Access.Hearts.Loaded ? "核对网易云红心" : Liked(song) ? "取消网易云喜欢" : "加入网易云喜欢"
        : Liked(song) ? "取消收藏" : "收藏";
    internal void UpdateHeartRows(IEnumerable<Song> known)
    {
        var before = heartRows;
        Song? focused = Tab == 2 && (uint)KeyboardRow < Tracks.Count ? Tracks[KeyboardRow] : null;
        heartOwner = Access.Hearts.Identity;
        heartRows = heartOwner != null ? Access.Hearts.Combine(Library.Liked, known) : null;
        totalFavorites = Access.Hearts.Count + Library.Liked.Count(song => !song.Cloud || !Access.Hearts.Has(song.Id));
        if (Tab == 2 && (before == null || heartRows == null || !before.SequenceEqual(heartRows)))
        {
            Refilter();
            if (focused != null) KeyboardRow = Tracks.FindIndex(x => x.Same(focused));
        }
        Revision++;
    }
    List<Song> Source => List?.Songs ?? (Tab switch { 1 => Library.Local, 2 => Favorites, 3 => Library.Recent, 4 => QueueItems, _ => [] });
    public List<Song> Tracks => filtered ?? Source;
    internal bool CanToggle(int index, TrackPosition position)
    {
        if (position.Linked || Catalog || (uint)index >= Tracks.Count) return false;
        if (IsQueue) return index == position.QueueIndex;
        if (position.SourceIndex != index || position.Count != Tracks.Count) return false;
        if (position.LocalFile != null) return Tracks[index].File == position.LocalFile;
        return (List != null ? position.ListKey == Key(List) : position.ListKey == null) &&
            position.Song?.Same(Tracks[index]) == true;
    }
    internal static (List<string> Files, int Index) LocalSelection(string?[] paths, int row, Func<string, bool> exists)
    {
        var files = new List<string>(paths.Length);
        int index = -1;
        for (int i = 0; i < paths.Length; i++)
        {
            if (paths[i] is not { } file || !exists(file)) continue;
            if (i == row) index = files.Count;
            files.Add(file);
        }
        return (files, index);
    }
    internal string EmptyMessage => this switch
    {
        { IsQueue: true, WaitingForRights: true } => "队列已保留，登录网易云后刷新权限",
        { IsQueue: true } => "右键歌曲，选择「添加到队列」",
        { Home: true } => "把喜欢的歌单带到桌面",
        { Picks: true } => "暂无推荐歌单，点「刷新推荐」再试",
        { Filter.Length: > 0 } => "未找到歌曲，试试其他关键词",
        { AddedOnly: true } => "当前没有新增可播曲目",
        { AvailableOnly: true } => "此筛选下暂无可播歌曲",
        { Recommended: true } => "暂无推荐歌曲，点「刷新推荐」再试",
        { List.IsQQAlbum: true } => "专辑暂无曲目，可在下方更新专辑",
        { List: not null } => "歌单暂无曲目，可在下方更新歌单",
        { Tab: 1 } => "选择音乐文件夹，匹配已导入的歌单",
        { Tab: 2 } when Access.Hearts.Reading => "正在同步网易云红心…",
        { Tab: 2 } when Access.Hearts.Error.Length > 0 => Access.Hearts.Error,
        { Tab: 2 } when Access.Hearts.Missing > 0 => "部分网易云曲目待加载，请稍后刷新",
        { Tab: 2 } => "点击歌曲旁的心形即可收藏",
        _ => "这里会记录最近播放的音乐"
    };
    public int Count => Catalog ? CatalogItems.Count : Tracks.Count;
    public string Title => List?.Name ?? (Tab switch { 1 => "本地音乐", 2 => "我喜欢的", 3 => "最近播放", 4 => "播放队列", 5 => "推荐歌单", _ => "我的音乐库" });
    public const double Row = 56;
    internal const int VisibleRows = 5;
    public double View => RowHeight * VisibleRows;
    public double Limit => Max(0, Count * RowHeight - View);
    string PositionKey => List == null ? "tab:" + Tab : Key(List);
    internal static string Key(MixList list) => list.Service + ":" + list.Id;
    public void Remember()
    {
        // Recommendations and their scroll offsets never enter settings.
        if (Picks) PicksScroll = Clamp(Round(Target / Row) * Row, 0, Limit);
        if (Recommended) return;
        if (Filter.Length == 0 && !AddedOnly && !AvailableOnly && Sort == SongSort.Original && !IsQueue)
            Positions[PositionKey] = Clamp(Round(Target / RowHeight), 0, Max(0, Count - VisibleRows)) * Row;
    }
    public void Select(int tab = 0, MixList? list = null)
    {
        Remember();
        Revision++; SelectionVersion++; Tab = tab; List = list; Hover = -1; Confirm = false; Status = "";
        Filter = ""; AvailableOnly = false; AddedOnly = false; Sort = SongSort.Original; Descending = false;
        Scroll = Target = 0;
        Refilter();
        RestoreScroll();
    }
    internal void RestoreScroll()
    {
        // Earlier releases expressed all saved rows in 56-unit increments.
        double saved = Picks ? PicksScroll : Recommended ? 0 :
            Round(Positions.GetValueOrDefault(PositionKey) / Row) * RowHeight;
        Scroll = Target = Clamp(saved, 0, Limit);
    }

    // Confirmation belongs to the displayed snapshot. A replacement with
    // the same platform ID is still a different removal target.
    internal bool CancelConfirmation(int next = UiKey.Outside)
    {
        if (!Confirm || next == (IsQueue ? UiKey.Clear : UiKey.Remove)) return false;
        Confirm = false;
        Status = "";
        Revision++;
        return true;
    }
    public void Refilter()
    {
        CancelConfirmation();
        Revision++;
        filtered = null;
        KeyboardRow = -1;
        if (!Catalog)
        {
            if (!Access.SignedIn) AddedOnly = false;
            IEnumerable<Song> rows = Source;
            if (Filter.Length > 0 || AvailableOnly || AddedOnly)
                rows = rows.Where(x => (!AddedOnly || Access.Added(x)) && (!AvailableOnly || Access.Confirmed(x)) && (Filter.Length == 0 || search.Value.Matches(x, Filter)));
            if (Sort != SongSort.Original && !IsQueue)
            {
                IEnumerable<Song> Ordered<T>(Func<Song, T> key) => Descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
                rows = Sort switch
                {
                    SongSort.Title => Ordered(x => x.Title),
                    SongSort.Artist => Ordered(x => x.Artist),
                    SongSort.Album => Ordered(x => x.Album),
                    SongSort.Added => Ordered(x => x.AddedAt),
                    _ => rows
                };
            }
            if (!ReferenceEquals(rows, Source)) filtered = rows.ToList();
            Playable = Tracks.Count(Access.Confirmed);
        }
        Scroll = Clamp(Scroll, 0, Limit);
        Target = Clamp(Target, 0, Limit);
    }
    public void Locate(int index)
    {
        if (index < 0 || index >= Count) return;
        Target = Clamp((index - 2) * RowHeight, 0, Limit);
        if (Abs(Scroll - Target) > 3 * View) Scroll = Target;
        Revision++;
    }
}
