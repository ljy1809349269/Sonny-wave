using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Net.Http;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using SonnyWave;
internal static class ImportChecks
{
    // Optional live UI checks use public playlists selected by the tester.
    internal static string NetPlaylistId => TestPlaylistId("SONNYWAVE_TEST_NETEASE_ID");
    internal static string QQPlaylistId => TestPlaylistId("SONNYWAVE_TEST_QQ_ID");

    static string TestPlaylistId(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name)?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 20 || !value.All(char.IsAsciiDigit))
            throw new InvalidOperationException($"Set {name} to a public playlist ID before running the live import checks.");
        return value;
    }

    static void Check(bool value, string test)
    {
        if (!value) throw new Exception(test);
        Console.WriteLine("OK " + test);
    }
    sealed class Redirect(string location) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Calls == 1) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Found) { Headers = { Location = new Uri(location) } });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""
                {"playlist":{"name":"Sample","trackCount":2,"tracks":[{"name":"One","id":21,"ar":[{"name":"A"},{"name":"B"}],"al":{"name":"C"}}]}}
                """) });
        }
    }
    public static async Task Offline()
    {
        string? Id(string text) => PlaylistLinks.ParseId(PlaylistLinks.Extract(text));
        Check(Id("分享歌单 http://music.163.com/#/playlist?id=123&uid=456 （来自网易云音乐）") == "123" &&
            Id("https://y.music.163.com/m/playlist?app=1&id=325") == "325" &&
            Id("https://i2.y.qq.com/n2/m/share/details/taoge.html?id=987&foo=11") == "987" &&
            Id("https://y.qq.com/n/ryqq/playlist/321") == "321" &&
            Id("https://y.qq.com/n/m/detail/taoge/index.html?id=123456") == "123456" &&
            Id("https://music.163.com/playlist/5678/1234/?userid=1234") == "5678" && Id("https://music.163.com/song?id=123") == null, "mobile, desktop and pasted share text");
        var handler = new Redirect("https://music.163.com/playlist?id=77");
        using var dummy = new HttpClient(handler);
        var list = await PlaylistLinks.Read("http://163cn.tv/abc", default, dummy);
        Check(handler.Calls == 2 && list.Songs[0].Artist == "A / B" && list.CountText == "1 / 2 首", "short link, partial, multiple artists");
        var invalid = new Redirect("https://example.org/playlist?id=123");
        using var blocked = new HttpClient(invalid);
        try { await PlaylistLinks.Read("https://c6.y.qq.com/base/fcgi-bin/u?__=x", default, blocked); throw new Exception("redirect"); }
        catch (InvalidDataException) { Check(invalid.Calls == 1, "foreign redirect blocked"); }
        var lib = new MusicLibrary();
        lib.Put(list); lib.Put(list);
        lib.AddFiles([new("One", "Other", "C", "", "wrong"), new("One", "A / B", "C", "", "right")]);
        var reload = JsonSerializer.Deserialize<MusicLibrary>(JsonSerializer.Serialize(lib))!;
        Check(reload.Lists.Single().Songs.Single().File == "right", "refresh, same-title artists, JSON round trip");
        var m = new Motion();
        var frames = new List<double>();
        for (int i = 0; i < 300; i++)
        {
            var old = m.Angle; m.Step(1d / 60, false, false, i < 90, null);
            double delta = (m.Angle - old + 360) % 360;
            if (delta > 200d / 60 + .001) throw new Exception("angle jump");
            if (i == 89) Check(m.Lift > .99 && m.Arm > .99 && m.Speed > 199, "33 1/3 RPM and stylus down");
            if (i == 97) Check(m.Lift < .2 && m.Arm > .9 && m.Speed > 110, "lift before return");
            frames.Add(delta);
        }
        Check(!m.Active && m.Speed == 0 && m.Arm == 0 && frames[92] > frames[115] && frames[115] > frames[140], "coast and idle stop");
    }
    public static async Task MatchLocal(Widget w)
    {
        var s = w.F.Shelf;
        var first = s.Library.Local[0];
        var list = s.Library.Put(new MixList(PlaylistLinks.Net, "1", "Test", 3, [first with { File = null }, new Song("missing", "B", "C", "87"), s.Library.Local[1] with { File = null }]));
        Check(list.Songs.Count(x => x.File != null) == 2 && list.Songs[1].File == null, "tag and filename matching");
        s.Select(0, list);
        await w.LibraryClick(101); Check(s.Library.Liked.Count == 1, "favorite");
        await w.LibraryClick(104); Check(w.P.Playing && w.P.Files.Count == 2 && w.P.Index == 1 && s.Library.Recent[0].File == list.Songs[2].File, "matched queue order and history");
        await w.LibraryClick(17); await w.LibraryClick(17); Check(s.Library.Lists.Count == 0 && File.Exists(first.File), "remove list only");
    }
    internal static void PanelShot(Widget w, string filename)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(143, 205, 253), Color.FromRgb(81, 132, 195), 65), null, new Rect(0, 0, 570, (290 + (int)Shelf.Extra)));
            dc.DrawRectangle(new VisualBrush(w.F) { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 570, (290 + (int)Shelf.Extra)) }, null, new Rect(0, 0, 570, (290 + (int)Shelf.Extra)));
        }
        var image = new RenderTargetBitmap(570, (290 + (int)Shelf.Extra), 96, 96, PixelFormats.Pbgra32); image.Render(drawing);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using var f = File.Create(Path.Combine(".check", filename + ".png")); png.Save(f);
    }
    public static async Task Panel(Widget w)
    {
        Directory.CreateDirectory(".check");
        w.Width = 570; w.Height = 290;
        w.StartWidget(); w.F.Wallpaper = null;
        await Task.Delay(280);
        var s = w.F.Shelf;
        var times = new List<double>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Frame(object? sender, EventArgs e) => times.Add(clock.Elapsed.TotalMilliseconds);
        CompositionTarget.Rendering += Frame;
        w.ToggleLibrary(); await Task.Delay(140); w.ToggleLibrary(); await Task.Delay(85); w.ToggleLibrary();
        await Task.Delay(830);
        Check(w.DesktopHandle != 0 && w.F.ActualHeight == (290 + (int)Shelf.Extra) && s.Amount == 1 && w.Hit(new Point(390, 313)) == 12, "desktop expansion / fast reversal");
        w.ToggleLibrary(); await Task.Delay(700);
        CompositionTarget.Rendering -= Frame;
        Check(w.F.ActualHeight == 290 && s.Amount == 0, "desktop collapse");
        var deltas = times.Zip(times.Skip(1), (x, y) => y - x).Where(x => x > 1).Order().ToArray();
        Console.WriteLine($"shelf frames {deltas.Length} median {deltas[deltas.Length / 2]:F2} p95 {deltas[(int)(.95 * deltas.Length)]:F2} max {deltas.Last():F2}");
        async Task Read(string input) => await w.CommitPlaylists([await w.ReviewList(input, CancellationToken.None)]);
        await Read($"https://y.qq.com/n/ryqq/playlist/{ImportChecks.QQPlaylistId}");
        s.Target = s.Limit; w.Wake(); await Task.Delay(1200);
        Check(s.Scroll == s.Limit && s.Scroll > 0, "scroll QQ Music");
        await Read($"分享歌单 https://music.163.com/#/playlist?id={ImportChecks.NetPlaylistId}");
        await Task.Delay(800);
        Check(s.Library.Lists.Count == 2 && s.List?.Service == PlaylistLinks.Net, "both live playlists in panel");
        await w.LibraryClick(11);
        for (int i = 0; i < 40 && s.Covers.Count < 2; i++) await Task.Delay(200);
        foreach (var mix in s.Library.Lists)
            Console.WriteLine($"public cover {mix.Service} host={ (Uri.TryCreate(mix.Cover, UriKind.Absolute, out var url) ? url.Host : "none") } ready={s.Covers.ContainsKey(LibraryViewModel.Key(mix))}");
        Check(s.Covers.Count >= 1, "public playlist artwork loads into the shelf");
        PanelShot(w, "shelf");
        await w.LibraryClick(100); w.Theme(); w.Switch(); await Task.Delay(1050); PanelShot(w, "detail");
        s.Target = s.Limit; w.Wake(); await Task.Delay(1150);
        Check(s.Scroll == s.Limit && s.Scroll > 0, "scroll all rows");
        Check(s.View == Shelf.Row * 5 && s.Hit(new Point(200, s.Top+s.Start+s.View-3)) == 100+(s.Count-1)*2, "fifth visible row hits final song");
        var before = s.List;
        try { await Read("https://music.163.com/song?id=123"); throw new Exception("bad link"); } catch (InvalidDataException) { }
        Check(s.Library.Lists.Count == 2 && s.List == before, "bad link keeps library");
        w.ToggleLibrary(); await Task.Delay(800);
        s.Select();
        double origin = w.Top = SystemParameters.WorkArea.Bottom - 300;
        w.ToggleLibrary(); await Task.Delay(950);
        Check(s.Offset > 0 && s.Amount == 1 && s.Hit(new Point(390, s.Top + 34)) == 12, "open above near bottom");
        w.ToggleLibrary(); await Task.Delay(700);
        Check(w.Top == origin && w.F.ActualHeight == 290, "preserve desktop position after collapse");
    }
    // Verify the live public catalogs and the same five-row controls as Panel,
    // without attaching a surface to Explorer or manipulating the user's desktop.
    internal static async Task QuietPanel(Widget w)
    {
        Directory.CreateDirectory(".check");
        var f = w.F;
        var s = f.Shelf;
        f.Wallpaper = null;
        // A detached VisualBrush has no parent to provide a layout slot. Size
        // it explicitly so a second render cannot re-measure it as 0 x 0.
        f.Width = 570; f.Height = 750;
        w.S.AutoConnect = false;
        var lists = new List<MixList>();
        Check(await Live(lists) == 0 && lists.Count == 2, "both public catalogs available");
        s.Open = true; s.Fit(0, 600); s.Settle();
        foreach (var entry in lists.AsEnumerable().Reverse())
        {
            var list = s.Library.Put(entry);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var image = await MusicSources.Shared.NetEase.Thumbnail(list, cancellation.Token);
            if (image != null) s.Covers[LibraryViewModel.Key(list)] = image;
        }
        Check(s.Covers.Count > 0, "playlist artwork in the off-screen library");
        s.Select();
        void Scene(bool dark, string name)
        {
            f.Cd = f.Dark = dark;
            f.Motion.Snap(dark, dark);
            f.Measure(new Size(570, 750)); f.Arrange(new Rect(0, 0, 570, 750));
            f.InvalidateVisual(); f.UpdateLayout();
            PanelShot(w, name);
            Check(f.ActualWidth == 570 && f.ActualHeight == 750, "measured player and drawer " + name);
        }
        void CheckTargets(params (double X, double Y, int Key)[] probes)
        {
            foreach (var (x, y, key) in probes)
            {
                var p = new Point(x, s.Top + y);
                if (VisualTreeHelper.HitTest(f, p)?.VisualHit != f || w.Hit(f.DesignPoint(p)) != key)
                    throw new Exception($"input mismatch in {s.Tab} at {x},{y} for {key}, hit={w.Hit(f.DesignPoint(p))} surface={f.ContainsSurface(p)}");
            }
            Check(true, $"{probes.Length} library control targets in {s.List?.Service ?? "home"}");
        }

        Scene(false, "shelf");
        CheckTargets((260, 34, 23), (410, 34, 12), (514, 33, 10), (91, 81, 34), (252, 81, 35), (423, 81, 36),
            (75, 127, 14), (252, 127, 15), (423, 127, 16),
            (425, 177, 100), (485, 177, 101), (124, 225, 102), (495, 225, 103), (82, 420, 12), (355, 420, 26), (477, 420, 25));
        await w.LibraryClick(100);
        Scene(true, "detail");
        Check(s.Net && s.View == 5 * Shelf.Row, "NetEase view, five visible rows");
        CheckTargets((55, 35, 11), (283, 32, 23), (429, 32, 13), (514, 33, 10),
            (95, 91, 20), (250, 91, 19), (390, 91, 27), (483, 91, 28), (160, 146, 100),
            (441, 146, 101), (88, 420, 22), (382, 420, 18), (492, 420, 17));
        await w.LibraryClick(22);
        Check(s.AvailableOnly && s.Tracks.All(s.Access.Confirmed), "on-screen filter button applies");
        await w.LibraryClick(22);
        Check(!s.AvailableOnly && s.Count == lists[0].Songs.Count, "on-screen filter button resets");
        await w.LibraryClick(11); await w.LibraryClick(102);
        Scene(false, "qq-detail");
        Check(!s.Net && s.List?.Service == MusicServices.QQ, "QQ Music opens from row two");
        CheckTargets((439, 34, 33), (441, 146, 101), (498, 146, 100), (90, 421, 13), (233, 421, 32), (360, 421, 18), (470, 421, 17));
        Check(!w.P.Playing && w.DesktopHandle == 0 && new System.Windows.Interop.WindowInteropHelper(w).Handle == 0,
            "no native window, desktop host or playback");
    }

    public static async Task<int> Live(List<MixList>? results = null)
    {
        int failed = 0;
        foreach (string link in new[] { $"https://music.163.com/#/playlist?id={ImportChecks.NetPlaylistId}", $"https://y.qq.com/n/ryqq/playlist/{ImportChecks.QQPlaylistId}" })
        {
            try
            {
                var list = await PlaylistLinks.Read(link);
                results?.Add(list);
                var first = list.Songs[0];
                if (first.Id == "" || first.Artist == "" || first.Album == "") throw new Exception("Incomplete metadata");
                Console.WriteLine($"OK {list.Service} {list.CountText} {first.Title} · {first.Artist} · {first.Album}");
            }
            catch (Exception e) { Console.WriteLine(e); failed = 1; }
        }
        return failed;
    }
}
