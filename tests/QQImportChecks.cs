using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SonnyWave;

internal static class QQImportChecks
{
    static void Check(bool ok, string test)
    {
        if (!ok) throw new InvalidOperationException(test);
        Console.WriteLine("OK " + test);
    }

    // Only the detached content tree is laid out. No system input or visible window.
    sealed class Form(PanelWindow win)
    {
        readonly FrameworkElement root = (FrameworkElement)win.Content;
        public IEnumerable<T> All<T>() where T : DependencyObject => QuietChecks.Walk<T>(root);
        public bool Has(string caption) => All<Button>().Any(b => Equals(b.Content, caption) && b.Visibility == Visibility.Visible);
        public bool Says(string value) => All<TextBlock>().Any(b => b.Text.Contains(value));
        public void Layout(string? name = null)
        {
            if (win.IsVisible || new WindowInteropHelper(win).Handle != IntPtr.Zero) throw new Exception("unexpected window");
            InteractionChecks.Render(root, (int)win.Width, (int)win.Height, name == null ? null : "quiet-" + name);
        }
        bool Hits(FrameworkElement target, double x, double y)
        {
            var point = target.TranslatePoint(new Point(x * target.ActualWidth, y * target.ActualHeight), root);
            DependencyObject? hit = VisualTreeHelper.HitTest(root, point)?.VisualHit;
            while (hit != null && hit != target) hit = VisualTreeHelper.GetParent(hit);
            return hit == target;
        }
        public void Click(string caption)
        {
            var button = All<Button>().SingleOrDefault(b => Equals(b.Content, caption));
            Check(button != null && button.IsEnabled && button.Visibility == Visibility.Visible && Hits(button, .5, .5),
                "enabled action with hit target " + caption);
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        }
        public async Task AwaitReview()
        {
            for (int i = 0; i < 600; i++)
            {
                Layout();
                if (Has("修改链接")) return;
                await Task.Delay(100);
            }
            throw new TimeoutException("Waiting for review");
        }
        public void SelectRow(string save)
        {
            var row = All<CheckBox>().Single();
            Check(row.IsChecked == true && Has(save) && row.ActualWidth > 320 &&
                new[] { .04, .35, .65, .95 }.All(x => new[] { .26, .5, .75 }.All(y => Hits(row, x, y))),
                "full-width choice including title, detail, gap and check mark");
            row.IsChecked = false;
            Layout();
            Check(!Has(save) && !Has("导入所选  (0)") && Says("点击上方条目"), "no inactive import action after deselection");
            row.IsChecked = true;
            Layout();
            Check(Has(save), "reselection restores action");
        }
    }

    // Explicit opt-in live check. Never save the URL, screenshot, account or album in the profile.
    public static async Task Share(Widget w)
    {
        var url = Environment.GetEnvironmentVariable("SONNYWAVE_TEST_SHARE") ?? throw new InvalidOperationException("missing test link");
        Environment.SetEnvironmentVariable("SONNYWAVE_TEST_SHARE", null);
        var drawer = w.F.Shelf;
        drawer.Open = true;
        var form = new Form(w.BuildImporter(url));
        form.Layout();
        Check(form.Says("分享链接") && !form.Says("1 个歌单"), "unresolved short link does not promise a playlist");
        form.Click("预览链接");
        await form.AwaitReview();
        Check(form.Says("核对专辑") && !form.Has("重新读取") && drawer.Library.Lists.Count == 0, "live QQ album preview leaves library unchanged");
        var button = form.All<Button>().Single(x => x.Content is string s && s.StartsWith("导入 ") && s.EndsWith(" 首"));
        string caption = (string)button.Content;
        form.SelectRow(caption);
        form.Click(caption);
        var list = drawer.Library.Lists.Single();
        Check(drawer.List == list && list.IsQQAlbum && list.Songs.Count == list.Total && list.Total > 0 &&
            list.Songs.All(x => !x.Cloud && x.File == null && x.Online == null && x.Id.Length > 0 && x.Art == list.Cover),
            "committed in memory in catalog-only mode " + list.Songs.Count + "/" + list.Total);
        var again = await w.ReviewList(list.Page, default);
        Check(again.Previous == list && !again.Protected && again.Added == 0 && again.Removed == 0 &&
            again.Incoming.Songs.SequenceEqual(list.Songs), "canonical page preserves every track in order on refresh");
        var image = await MusicSources.Shared.NetEase.Thumbnail(list, default);
        Check(image?.PixelWidth > 0 && !w.IsVisible && w.DesktopHandle == IntPtr.Zero && !w.P.Playing, "live cover decodes, no window or audio");
    }

    const string Short = "https://c6.y.qq.com/base/fcgi-bin/u?__=sample";
    const string Album = "https://i.y.qq.com/n2/m/share/details/album.html?ADTAG=share&albumId=12345&channelId=100";
    const string Web = "https://y.qq.com/n/ryqq/albumDetail/002ABCDe000001";
    const string Playlist = "https://y.qq.com/n/ryqq/playlist/12345";


    sealed class Fixture : HttpMessageHandler
    {
        public string Redirect = Album;
        public bool StalePage, EmptyPage;
        public int Hops;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var address = request.RequestUri!;
            if (request.Headers.Contains("Cookie") || request.Headers.Authorization != null ||
                request.Method != HttpMethod.Get || address.Scheme != "https") throw new Exception("non-public request");
            if (address.Host == "c6.y.qq.com")
            {
                Hops++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Redirect) } });
            }
            if (address.Host != "c.y.qq.com") throw new Exception("unexpected domain");
            string body;
            if (address.Query.Contains("disstid=12345"))
                body = """{"cdlist":[{"dissname":"夜航歌单","songnum":1,"songlist":[{"songmid":"A","songname":"夜航","singer":[{"name":"声屿"}]}]}]}""";
            else
            {
                if (!address.Query.Contains("albumid=12345") && !address.Query.Contains("albummid=002ABCDe000001"))
                    throw new Exception("wrong album endpoint");
                bool second = address.Query.Contains("song_begin=2");
                string rows = second ? EmptyPage ? "" : """{"songname":"日落以后","songmid":"c3","singer":[{"name":"声屿"}]}""" :
                    """{"songname":"晨雾","songmid":"a1","singer":[{"name":"声屿"}]},{"songname":"海岸 &amp; 风","songmid":"b2","singer":[{"name":"声屿"},{"name":"林湾"}]}""";
                body = $$$"""  {"code":0,"data":{"id":"12345","mid":"002ABCDe000001","name":"潮汐来信","total_song_num":3,"total":3,"song_begin":{{{(second && !StalePage ? 2 : 0)}}},"list":[{{{rows}}}]}}""";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
    static async Task Reject(Func<Task> call, string label)
    {
        try { await call(); }
        catch (InvalidDataException) { Check(true, label); return; }
        throw new Exception(label);
    }

    static void Storage(MusicLibrary library)
    {
        var root = Path.GetFullPath(Path.Combine(".check", "qqalbum-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var store = new LibraryStore(root);
        store.Load();
        store.Save(library);
        var cold = new LibraryStore(root).ReadOnly();
        var file = Path.Combine(root, "catalog.zip");
        BackupArchive.Write(file, cold, SettingsStore.Export(new()));
        var snapshot = BackupArchive.Read(file);
        Check(LibraryRows.Equivalent(library, cold) && LibraryRows.Equivalent(snapshot.Library, library) &&
            cold.Lists.Select(x => x.Id).Distinct().Count() == 2, "SQLite restart and portable archive preserve album and same-number playlist");
        var invalid = cold.Copy();
        invalid.Lists[0] = invalid.Lists[0] with { Id = "album:12345&x=1" };
        var broken = Path.Combine(root, "invalid.zip");
        BackupArchive.Write(broken, invalid, SettingsStore.Export(new()));
        try { BackupArchive.Read(broken); throw new Exception("invalid album ID"); }
        catch (InvalidDataException) { Check(true, "reject noncanonical stored album key"); }
    }

    public static async Task Endurance(Widget w)
    {
        using var client = new HttpClient(new Fixture());
        var lib = w.F.Shelf.Library;
        var initial = lib.Lists.Count;
        var win = w.BuildImporter(Short, read: async (input, ct, report) =>
            ImportReview.Compare(await PlaylistLinks.Read(input, ct, client, report), lib));
        try
        {
            var form = new Form(win);
            form.Layout();
            var button = form.All<Button>().Single(x => Equals(x.Content, "预览链接"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            await form.AwaitReview();
            string action = lib.Lists.Any(x => x.IsQQAlbum && x.Id == "album:12345") ? "确认更新" : "导入 3 首";
            if (!form.Has(action) || lib.Lists.Count != initial || !form.Says("核对专辑"))
                throw new InvalidOperationException("silent QQ review while playing");
        }
        finally { win.Close(); }
    }

    public static async Task Run(Widget w)
    {
        await RollingImport();
        Check(PlaylistLinks.ParseId(new Uri(Album)) == "album:12345" && PlaylistLinks.ParseId(new Uri(Web)) == "album:002ABCDe000001" &&
            PlaylistLinks.ParseId(new Uri(Playlist)) == "12345", "mobile and desktop album keys distinct from playlists");
        Check(PlaylistLinks.Inspect("https://y.qq.com/n/ryqq/songDetail/xyz?albumid=12345").Single().Error?.Contains("单曲") == true &&
            PlaylistLinks.Inspect("https://music.163.com/album?id=12345").Single().Error?.Contains("网易云") == true &&
            PlaylistLinks.Inspect("https://i.y.qq.com/n2/m/share/details/album.html?albumId=123%267").Single().Error != null,
            "reject songs, malformed IDs and unsupported album sources");
        var stub = new Fixture();
        using var client = new HttpClient(stub);
        var album = await PlaylistLinks.Read(Short, client: client);
        var web = await PlaylistLinks.Read(Web, client: client);
        var playlist = await PlaylistLinks.Read(Playlist, client: client);
        Check(stub.Hops == 1 && album.Id == web.Id && album.IsQQAlbum && !playlist.IsQQAlbum && album.Songs.SequenceEqual(web.Songs) &&
            album.Songs.Select(x => x.Title).SequenceEqual(["晨雾", "海岸 & 风", "日落以后"]) &&
            album.Songs[1].Artist == "声屿 / 林湾" && album.Songs.All(x => x.Album == album.Name && !x.Cloud && x.Online == null),
            "redirect, two pages, canonical ID, multiple artists, entity decoding and original track order");
        stub.StalePage = true;
        await Reject(() => PlaylistLinks.Read(Album, client: client), "reject repeated page");
        stub.StalePage = false;
        stub.EmptyPage = true;
        var partial = await PlaylistLinks.Read(Album, client: client);
        Check(partial.Songs.Count == 2 && partial.Total == 3, "empty second page remains partial");
        stub.EmptyPage = false;
        stub.Redirect = "https://example.invalid/album/12345";
        await Reject(() => PlaylistLinks.Read(Short, client: client), "reject non-QQ redirect before requesting it");
        stub.Redirect = "https://music.163.com/playlist?id=12345";
        await Reject(() => PlaylistLinks.Read(Short, client: client), "reject cross-platform redirect");
        stub.Redirect = Short;
        await Reject(() => PlaylistLinks.Read(Short, client: client), "bounded redirect chain");
        stub.Redirect = Album;
        var drawer = w.F.Shelf;
        drawer.Open = true;
        var lib = drawer.Library;
        lib.AddFiles([new("晨雾", "声屿", "潮汐来信", "", File: @"C:\fixture\morning.flac")]);
        async Task<ImportReview> Load(string input, CancellationToken token, IProgress<ImportProgress>? progress)
        {
            var item = await PlaylistLinks.Read(input, token, client, progress);
            return ImportReview.Compare(lib.Match(item), lib);
        }

        foreach (bool dark in new[] { false, true })
        {
            w.F.Dark = dark;
            var suffix = dark ? "-dark" : "";
            var win = w.BuildImporter(Short, read: Load);
            var form = new Form(win);
            form.Layout("import" + suffix);
            form.Click("预览链接");
            await form.AwaitReview();
            form.Layout("review" + suffix);
            Check(form.Says("核对专辑") && form.Says("01    晨雾") && form.Says("本地匹配 1 首") && lib.Lists.Count == 0, "preview counts only local matches");
            form.SelectRow("导入 3 首");
            form.Click("修改链接");
            form.Layout();
            Check(form.All<TextBox>().Single().Text == Short, "edit keeps entered link");
            win.Close();
        }
        var cancelWin = w.BuildImporter(Short, read: async (_, token, _) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        var cancel = new Form(cancelWin);
        cancel.Layout();
        cancel.Click("预览链接");
        cancel.Layout();
        cancel.Click("取消读取");
        for (int i = 0; i < 40 && !cancel.Says("已取消"); i++) { await Task.Delay(15); cancel.Layout(); }
        Check(cancel.Has("预览链接") && cancel.Says("已取消") && lib.Lists.Count == 0, "cancel returns to input with no write");
        cancelWin.Close();
        var firstPartial = w.BuildImporter(Album, read: (_, _, _) => Task.FromResult(ImportReview.Compare(partial, lib)));
        var part = new Form(firstPartial);
        part.Layout();
        part.Click("预览专辑");
        await part.AwaitReview();
        Check(part.Says("2 / 3 首") && part.All<CheckBox>().Single().IsChecked == false && !part.Has("导入 2 首"),
            "partial first import remains opt-in");
        part.All<CheckBox>().Single().IsChecked = true;
        part.Layout();
        Check(part.Has("导入 2 首"), "explicitly choosing a partial album uses only the visible count");
        firstPartial.Close();
        int tries = 0;
        var retry = new Form(w.BuildImporter(Short, read: (link, token, report) =>
            ++tries == 1 ? Task.FromException<ImportReview>(new HttpRequestException()) : Load(link, token, report)));
        retry.Layout();
        retry.Click("预览链接");
        await retry.AwaitReview();
        retry.Layout("review-error");
        Check(!retry.All<CheckBox>().Any() && !retry.Has("导入所选  (0)") && retry.Says("连接失败"), "failed preview offers recovery, no zero-selection import");
        retry.Click("重新读取");
        await retry.AwaitReview();
        retry.Click("导入 3 首");
        Check(tries == 2 && drawer.List?.IsQQAlbum == true && lib.Lists.Single().Songs.Count(x => x.File != null) == 1,
            "retry and commit once in transient music library");
        var saved = lib.Lists.Single();
        var protectedReview = ImportReview.Compare(partial, lib);
        await Reject(() => w.CommitPlaylists([protectedReview]), "never overwrite a full album from an incomplete response");
        Check(protectedReview.Protected && lib.Lists.Single() == saved, "existing album unchanged");
        var batch = new Form(w.BuildImporter(Album + "\n" + Web + "\n" + Playlist, read: Load));
        batch.Layout();
        batch.Click("预览链接");
        await batch.AwaitReview();
        Check(batch.Says("合并 1 个重复项") && batch.All<CheckBox>().Count() == 2, "numeric and MID links to the same album merge");
        batch.Click("导入所选  (2)");
        Check(lib.Lists.Count == 2 && lib.Lists[0].IsQQAlbum && lib.Lists[1].Id == "12345", "batch update keeps same-number playlist");
        await w.SyncLists(true, (item, token) => Load(item.Page, token, null));
        Check(w.SyncMessage.Contains("已检查 2 份") && drawer.List == lib.Lists[0] && lib.Lists[0].Songs.Count == 3,
            "library sync retains selected album and original order");
        Storage(lib);
        int failures = 0;
        var mixedWin = w.BuildImporter(Album + "\n" + Playlist, read: (link, token, report) =>
            link == Playlist && ++failures == 1 ? Task.FromException<ImportReview>(new HttpRequestException()) : Load(link, token, report));
        var mixed = new Form(mixedWin);
        mixed.Layout();
        mixed.Click("预览链接");
        await mixed.AwaitReview();
        mixed.All<CheckBox>().Single().IsChecked = false;
        mixed.Layout();
        mixed.Click("重试未完成项");
        await mixed.AwaitReview();
        Check(mixed.All<CheckBox>().Select(x => x.IsChecked).SequenceEqual([false, true]) && mixed.Has("确认更新"),
            "retrying a failed item respects manually deselected results");
        mixedWin.Close();
        await Endurance(w);
        Check(!w.IsVisible && w.DesktopHandle == IntPtr.Zero && !w.P.Playing, "silent endurance preview leaves the player alone");
    }

    static async Task RollingImport()
    {
        var root = Path.GetFullPath(Path.Combine(".check", "import-history-" + Guid.NewGuid().ToString("N")));
        var before = HistoryChecks.RollingFixture(root);
        var store = new LibraryStore(root);
        var tracks = Enumerable.Range(1, 10).Select(n => new Song("Track " + n, "Fixture", "Sample",
            "A" + n.ToString("D13"))).ToList();
        var album = new MixList(MusicServices.QQ, "album:12345", "Sample", tracks.Count, tracks);
        static async Task Settled(Func<bool> done)
        {
            for (int i = 0; i < 300 && !done(); i++) await Task.Delay(20);
            if (!done()) throw new TimeoutException("waiting for silent import");
        }
        async Task<(PanelWindow Window, Form Form)> Review(Widget widget)
        {
            var shelf = widget.F.Shelf;
            shelf.Open = true;
            var window = widget.BuildImporter(Album, read: (_, _, _) =>
                Task.FromResult(ImportReview.Compare(shelf.Library.Match(album), shelf.Library)));
            var form = new Form(window);
            form.Layout();
            form.Click("预览专辑");
            await form.AwaitReview();
            return (window, form);
        }
        var first = new Widget(true, root);
        try
        {
            var (window, form) = await Review(first);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            Check(!first.F.Shelf.ReadOnly && form.Says("本地匹配 0 首") && form.Says("导入无需本地文件") &&
                LibraryRows.Equivalent(before, first.F.Shelf.Library), "zero matches and 80 recent plays still permit album import");
            form.SelectRow("导入 10 首");
            form.Click("导入 10 首");
            await Settled(() => closed);
            Check(first.F.Shelf.List?.Id == album.Id && first.F.Shelf.List.Songs.SequenceEqual(tracks),
                "confirmed import opens the saved album without playback");
        }
        finally { first.Close(); }
        var saved = new LibraryStore(root).Load();
        var expected = before.Copy();
        expected.Lists.Insert(0, album with { Updated = saved.Lists[0].Updated });
        Check(LibraryRows.Equivalent(saved, expected), "reopen retains the 10 new tracks, previous playlists, favorites, history and queue");
        var legacyPath = Path.Combine(root, "library.json");
        var intact = File.ReadAllBytes(legacyPath);
        var edited = LibraryStore.Parse(intact);
        edited.Liked.Add(edited.Recent[0]);
        File.WriteAllBytes(legacyPath, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(edited));
        var database = File.ReadAllBytes(store.Database);
        var blocked = new Widget(true, root);
        try
        {
            var (window, form) = await Review(blocked);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            Check(blocked.F.Shelf.ReadOnly && form.Says("只读") && !form.Has("确认更新") &&
                form.Has("重新检查音乐库"), "visible read-only explanation replaces a disabled save button");
            form.Layout("review-protected");
            form.Click("重新检查音乐库");
            await Settled(() => window.IsEnabled);
            form.Layout();
            Check(blocked.F.Shelf.ReadOnly && form.Says("仍有冲突") && File.ReadAllBytes(store.Database).SequenceEqual(database),
                "retry cannot bypass a genuine conflict");
            File.WriteAllBytes(legacyPath, intact);
            form.Click("重新检查音乐库");
            await Settled(() => window.IsEnabled);
            form.Layout();
            Check(!blocked.F.Shelf.ReadOnly && !closed && form.All<CheckBox>().Single().IsChecked == true &&
                form.Has("确认更新") && File.ReadAllBytes(store.Database).SequenceEqual(database),
                "retry restores the selected action but never saves automatically");
            form.Click("确认更新");
            await Settled(() => closed);
        }
        finally { blocked.Close(); }
        var updated = new LibraryStore(root).Load();
        expected.Lists[0] = album with { Updated = updated.Lists[0].Updated };
        Check(LibraryRows.Equivalent(expected, updated), "confirmation after retry updates one copy and preserves all other data");
    }
}
