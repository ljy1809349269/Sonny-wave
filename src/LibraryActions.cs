using System.Diagnostics;
using System.Threading;

namespace SonnyWave;

internal sealed partial class Widget
{
    Shelf Drawer => F.Shelf;
    readonly CancellationTokenSource lifetime = new();
    bool libraryReadOnly => Drawer.ReadOnly;
    string? lastSong;
    LibraryWriter? writer;
    long published;
    void LoadLibrary()
    {
        if (transient) return;
        try
        {
            Drawer.Library = libraryStore.Load();
            settingsStore.RecoverQueuePosition(S, Drawer.Library.Queue);
            if (libraryStore.Migrated) events.Record(AppEvent.LibraryMigrated);
            writer = new LibraryWriter(libraryStore, Drawer.Library.Copy());
        }
        catch
        {
            events.Record(AppEvent.LibraryReadOnly);
            Drawer.ReadOnly = true;
            try { Drawer.Library = libraryStore.Fallback(); } catch { }
            Drawer.Status = "音乐库只读，原文件已保留";
        }
    }
    async Task<bool> RecheckLibrary()
    {
        if (!libraryReadOnly || closed || restoringSnapshot || writer != null || transient) return false;
        var visible = Drawer.Library.Copy();
        try
        {
            if (!await Task.Run(() => libraryStore.ReopenUnchanged(visible)) || closed || restoringSnapshot ||
                !libraryReadOnly || writer != null || !LibraryRows.Equivalent(Drawer.Library, visible)) return false;
        }
        catch (Exception) { return false; }
        writer = new LibraryWriter(libraryStore, visible);
        Drawer.ReadOnly = false;
        Drawer.Status = "";
        Drawer.Revision++;
        NotifyFolderState();
        Wake();
        return true;
    }
    async Task ChangeLibrary(Action<MusicLibrary> change)
    {
        if (libraryReadOnly || closed || restoringSnapshot) throw new IOException("音乐库只读");
        if (transient)
        {
            var copy = Drawer.Library.Copy();
            change(copy);
            Drawer.Library.Publish(copy);
        }
        else
        {
            var (number, snapshot) = await writer!.Edit(change);
            if (closed || number <= published) return;
            published = number;
            Drawer.Library.Publish(snapshot);
        }
        Drawer.Revision++;
    }

    async Task<bool> TryChangeLibrary(Action<MusicLibrary> change)
    {
        try { await ChangeLibrary(change); return !closed; }
        catch (Exception)
        {
            events.Record(AppEvent.LibraryWriteFailed);
            Drawer.Status = libraryReadOnly ? "音乐库只读，原文件已保留" : "未能保存，原音乐库未变";
            if (!closed) Hint(Drawer.Status);
            return false;
        }
    }

    async Task<bool> IndexFiles(string[] files)
    {
        if (files.Length == 0 || libraryReadOnly) return false;
        var local = await Task.Run(() => LocalMusic.Scan(files));
        if (closed || !await TryChangeLibrary(library => library.AddFiles(local))) return false;
        var s = Drawer;
        if (s.Recommended && s.List != null) s.List = s.Library.Match(s.List);
        else if (s.List != null) s.List = s.Library.Lists.FirstOrDefault(x => x.Id == s.List.Id && x.Service == s.List.Service);
        s.Refilter(); Wake();
        return true;
    }

    void RememberSong()
    {
        if (!P.Playing || P.Linked || libraryReadOnly) return;
        if (P.CurrentCloud is Song online)
        {
            var key = online.Cloud ? "n:" + online.Id : online.QQ ? "q:" + online.Id : online.File;
            if (lastSong == key) return;
            lastSong = key;
            _ = RecordPlay(online); return;
        }
        if (P.Index < 0 || P.Index >= P.Files.Count) return;
        var path = P.Files[P.Index];
        if (lastSong == path) return;
        lastSong = path;
        var song = Drawer.Library.Local.FirstOrDefault(x => x.File == path) ?? new Song(P.Title, P.Artist, "", "", path);
        _ = RecordPlay(song);
    }

    async Task RecordPlay(Song song)
    {
        if (await TryChangeLibrary(library => library.Played(song)) && Drawer.Tab == 3)
        {
            Drawer.Refilter();
            Wake();
        }
    }

    internal void LibraryShortcut()
    {
        if (Drawer.IsQueue)
        {
            Drawer.Select();
            if (Drawer.Open) { Wake(); return; }
        }
        ToggleLibrary();
    }
    internal void ToggleLibrary()
    {
        if (F.Down != -1 || drag != null || F.IsMouseCaptured) CancelPress();
        var s = Drawer;
        // Changing the native bounds can synchronously dispatch a pending WPF frame.
        // Publish the target first so that frame never shrinks an opening drawer.
        if (!s.Open && !F.VinylMode && F.Layout != PlayerLayout.Full) ResizeLayout(PlayerLayout.Full);
        s.CancelConfirmation();
        s.Open = !s.Open;
        if (F.VinylMode) F.Dock.ListChanged(s.Open);
        if (!s.Open) { heartTitles?.Cancel(); CancelRecommendations(); s.Remember(); AnnouncePlayer(); Save(); }
        else if (s.IsQueue) RefreshQueue();
        if (s.Open && s.Amount == 0) PlacePlayer(PlayerOrigin);
        if (s.Open && !s.Busy && !libraryReadOnly) s.Status = "";
        s.Revision++; s.Hover = UiKey.Outside;
        F.NoticeLife = 0;
        Wake();
        if (s.Open && P.Access.Hearts.RefreshOnOpen) _ = RefreshHearts(true);
        else if (s.Open && s.Tab == 2) _ = ResolveHeartTitles();
        if (s.Open && s.Recommended && P.Access.SignedIn)
        {
            var day = RecommendationDay();
            if (s.Tab == 6 && dailyDate != day) _ = Discover(RefreshPicks);
            else if (s.Tab == 5 && picksDate != day) _ = Discover(BrowsePicks);
        }
    }
    void ArrangeDrawer(double anchor)
    {
        // Keep the record fixed. Fit the drawer alone to this monitor, including the taskbar.
        double z = Width / F.DesignWidth;
        var bounds = BoundsOf(ScreenAt(Left + Width / 2, anchor + F.DesignHeight * z / 2));
        double above = (anchor - bounds.Top) / z;
        double below = (bounds.Bottom - anchor) / z - F.DesignHeight;
        var height = Drawer.FitForPlayer(above, below, z, F.DesignWidth, F.DesignHeight);
        Top = anchor - Drawer.Offset * z;
        Height = height * z;
        Reposition();
    }
    void CollapseSize()
    {
        if (F.VinylMode && S.Layout != F.Layout) ResizeLayout(S.Layout);
        if (F.Layout != PlayerLayout.Full) return;
        if (Height <= Width * F.DesignHeight / F.DesignWidth + .1 && Drawer.Offset == 0 && Drawer.Dock == null) return;
        double anchor = Top + Drawer.Offset * Width / F.DesignWidth;
        Drawer.Dock = null; Drawer.Offset = 0; Drawer.Scale = 1;
        Top = anchor;
        Height = F.DesignHeight * Width / F.DesignWidth;
        if (S.Layout != F.Layout) ResizeLayout(S.Layout);
        else Reposition();
    }
    async Task MatchFolder(Window? source = null)
    {
        if (Drawer.Busy || libraryReadOnly) { Hint(libraryReadOnly ? "音乐库当前为只读" : "正在匹配本地歌曲"); return; }
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择本地音乐文件夹进行匹配" };
        if (dlg.ShowDialog(source ?? this) != true) return;
        var s = Drawer;
        if (source != null)
        {
            source.Close();
            s.Select(1);
            if (!s.Open) ToggleLibrary();
        }
        s.Busy = true; s.Status = "正在读取本地歌曲…"; NotifyFolderState(); Wake();
        try
        {
            var files = await Task.Run(() => Directory.EnumerateFiles(dlg.FolderName, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System })
              .Where(x => LocalMusic.Formats.Contains(Path.GetExtension(x), StringComparer.OrdinalIgnoreCase)).ToArray());
            if (files.Length == 0) s.Status = "没有找到支持的音乐文件";
            else if (await IndexFiles(files)) s.Status = $"已扫描 {files.Length} 首本地音乐";
        }
        catch { s.Status = "无法读取文件夹，请重新选择"; }
        finally { s.Busy = false; NotifyFolderState(); Wake(); }
    }
    void Visit(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Drawer.Status = "无法打开浏览器"; Wake(); }
    }
    readonly Dictionary<string, (int Index, Song Track, double Seconds)> listPositions = new();

    async Task PlaySelection(IReadOnlyList<Song> tracks, int index, MixList? source, bool resumeList = false)
    {
        pendingNetEase = null;
        if (P.Queue is { ListKey: { } from } old && !P.Linked && !P.Busy && P.Status.State != TransportState.Failed)
        {
            double at = P.Duration > 0 && P.Seconds >= P.Duration - 1 ? 0 : P.Seconds;
            if (!from.StartsWith(MusicServices.Net + ":daily:", StringComparison.Ordinal) || from == Drawer.TodayKey)
                listPositions[from] = (old.SourceIndex, old.Current, at);
        }
        string? key = source == null ? null : LibraryViewModel.Key(source);
        double resume = 0;
        if (resumeList && key != null && listPositions.TryGetValue(key, out var mark))
        {
            int found = mark.Index;
            if ((uint)found >= tracks.Count || !tracks[found].Same(mark.Track))
            {
                found = -1;
                for (int i = 0; i < tracks.Count; i++)
                    if (tracks[i].Same(mark.Track)) { found = i; break; }
            }
            if (found >= 0 && P.CanPlay(tracks[found])) { index = found; resume = mark.Seconds; }
        }
        await P.PlayList(tracks, index, key, resume);
        if (!closed) Save();
    }

    internal async Task LibraryClick(int key)
    {
        var s = Drawer;
        if (s.CancelConfirmation(key)) Wake();
        if (s.ReadOnly && (key is UiKey.Import or UiKey.Update or UiKey.Remove or UiKey.MatchFolder ||
            !s.Catalog && UiKey.IsExtra(key) || key == UiKey.SavePick && s.StoredPick == null))
        { Hint("音乐库为只读，暂时无法保存更改"); return; }
        if (key is UiKey.Library or UiKey.Collapse) { ToggleLibrary(); return; }
        if (key == UiKey.Surface) return;
        if (key == UiKey.Refresh && s.Tab == 2) { await ManualHeartRefresh(); return; }
        if (s.Home && key is (BrowseDaily or PlayDaily or BrowsePicks) || s.Recommended && key is (RefreshPicks or SavePick))
        { await Discover(key); return; }
        if (s.Picks && key >= UiKey.FirstRow)
        {
            int row = UiKey.Index(key);
            if (row < s.Suggestions.Count) await Discover(key, s.Suggestions[row]);
            return;
        }
        CancelRecommendations();
        if (key == UiKey.Settings) { ShowPreferences(); return; }
        if (key == UiKey.Account) { if (s.Home) ShowPreferences(selected: SettingsPage.Account); else ShowAccount(); return; }
        if (key == UiKey.QQAccount) { ShowPreferences(selected: SettingsPage.Account); return; }
        if (s.Busy && key is UiKey.Import or UiKey.MatchFolder)
        {
            Hint("正在读取本地歌曲，完成后可继续导入"); return;
        }
        s.Status = "";
        if (key == UiKey.Queue) { OpenQueue(); return; }
        if (key == UiKey.Locate) { LocateCurrent(); return; }
        if (key == UiKey.Sort) { SortMenu(); return; }
        if (key == UiKey.Clear && s.IsQueue)
        {
            if (s.Confirm) EmptyQueue();
            else { s.Confirm = true; s.Status = "再点一次确认清空，保留原歌单和歌曲"; Wake(); }
            return;
        }
        if (key is UiKey.Shuffle or UiKey.Repeat && s.IsQueue)
        {
            if (P.Linked)
            {
                if (key == UiKey.Shuffle) { SelectMode(false); s.Status = "已切回独立播放"; Wake(); }
                return;
            }
            int requested = key == UiKey.Shuffle ? 1 : 2;
            SetOrder(options.Order == requested ? 0 : requested);
            return;
        }
        if (key == UiKey.Platform && s.List is { Service: MusicServices.QQ } list) { Visit(list.Page); return; }
        if (key == UiKey.Back) { F.NoticeLife = 0; s.Select(s.Tab == 5 && s.List != null ? 5 : 0); }
        else if (key == UiKey.Import) ShowImport();
        else if (key == UiKey.MatchFolder) await MatchFolder();
        else if (key is >= UiKey.Local and <= UiKey.Recent)
        {
            s.Select(key - UiKey.Local + 1);
            if (key == UiKey.Liked && P.Access.Hearts.Connected)
            {
                PublishHearts();
                if (P.Access.Hearts.RefreshOnOpen) _ = RefreshHearts(true);
                else _ = ResolveHeartTitles();
            }
        }
        else if (key == UiKey.Update && s.List != null && !s.Recommended)
        {
            ShowImport(s.List.Page, preview: true);
        }
        else if (key == UiKey.Search) SearchTracks();
        else if (key == UiKey.Added)
        {
            s.AddedOnly = !s.AddedOnly;
            s.AvailableOnly = false; s.Filter = ""; s.Target = s.Scroll = 0; s.Refilter();
        }
        else if (key == UiKey.Filter)
        {
            if (s.Filter.Length > 0) s.Filter = "";
            else { s.AvailableOnly = !s.AvailableOnly; s.AddedOnly = false; }
            s.Target = s.Scroll = 0; s.Refilter();
        }
        else if (key == UiKey.PlayAll)
        {
            int first = s.Tracks.FindIndex(P.CanPlay);
            if (first >= 0 && (P.Playing || P.Busy) && s.CanToggle(first, TrackPosition.From(P)))
                s.Status = P.Busy ? "正在加载第一首可播歌曲…" : "正在播放第一首可播歌曲";
            else if (first >= 0) await LibraryClick(UiKey.Row(first));
            else if (s.Net && !P.Access.SignedIn && s.Tracks.Count > 0) RequestNetEaseSong(s.Tracks, 0);
            else s.Status = "没有可播放的歌曲";
        }
        else if (key == UiKey.Remove && s.List != null && !s.Recommended)
        {
            if (s.Confirm)
            {
                var chosen = s.List;
                s.Confirm = false;
                if (await TryChangeLibrary(library =>
                {
                    if (!library.Lists.Remove(chosen)) throw new InvalidDataException();
                }) && s.List == chosen) { listPositions.Remove(LibraryViewModel.Key(chosen)); s.Select(); }
            }
            else { s.Confirm = true; s.Status = "仅移除本地歌单记录"; }
        }
        else if (key >= UiKey.FirstRow)
        {
            int i = UiKey.Index(key);
            if (i >= s.Count) return;
            if (s.Home)
            {
                var mix = s.Library.Lists[i];
                if (!UiKey.IsExtra(key)) s.Select(0, mix);
                else await PlayMix(mix);
            }
            else
            {
                var track = s.Tracks[i];
                if (UiKey.IsExtra(key)) await ChangeHeart(track, !s.Liked(track));
                else if (s.IsQueue)
                {
                    ++importRevision;
                    if (s.CanToggle(i, TrackPosition.From(P))) await P.Toggle();
                    else await P.JumpQueue(i);
                    Save();
                }
                else if (P.CanPlay(track) && s.CanToggle(i, TrackPosition.From(P)))
                {
                    ++importRevision;
                    await P.Toggle();
                }
                else if (track.Cloud || track.QQ || track.File != null && s.Tracks.Any(t => t.Cloud || t.QQ))
                {
                    if (!P.CanPlay(track))
                    {
                        if (!P.Access.SignedIn) RequestNetEaseSong(s.Tracks, i);
                        else Hint("当前账号暂不可播，可选择「仅看可播」");
                        return;
                    }
                    importRevision++;
                    await PlaySelection(s.Tracks, i, s.List);
                }
                else if (track.File == null) { if (s.List != null) await LibraryClick(s.Recommended ? UiKey.Refresh : UiKey.Update); else Hint("这首歌缺少来源，请更新歌单"); }
                else
                {
                    int intent = ++importRevision, view = s.SelectionVersion;
                    var paths = s.Tracks.Select(x => x.File).ToArray();
                    var queue = await Task.Run(() => LibraryViewModel.LocalSelection(paths, i, File.Exists));
                    if (closed || intent != importRevision || view != s.SelectionVersion) return;
                    if (queue.Index < 0)
                    {
                        s.Status = "找不到文件，请重新匹配文件夹"; Wake(); return;
                    }
                    P.Files = queue.Files;
                    if (s.Open) ToggleLibrary();
                    await P.Open(queue.Index, true); Save();
                }
            }
        }
        Wake();
    }
}
