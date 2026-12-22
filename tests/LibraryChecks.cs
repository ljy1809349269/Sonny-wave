using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using SonnyWave;

internal static class LibraryChecks
{
    static void Check(bool result, string what)
    {
        if (!result) throw new InvalidOperationException(what);
        Console.WriteLine("OK " + what);
    }

    internal static void Render(Widget w, string name)
    {
        var f = w.F;
        f.Wallpaper = null;
        f.Measure(new Size(570, 750));
        f.Arrange(new Rect(0, 0, 570, 750));
        f.Shelf.Amount = 1;
        f.NoticeLife = 0;
        f.InvalidateVisual(); f.UpdateLayout();
        var bitmap = new RenderTargetBitmap(570, 750, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(f);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(".check", name + ".png")); png.Save(stream);
    }
    internal static async Task Run(Widget unused)
    {
        string folder = Path.GetFullPath(Path.Combine(".check", "queue-" + Guid.NewGuid().ToString("N")));
        var tracks = Enumerable.Range(1, 3564).Select(i => new Song("晚风 " + i, "午后", "旧唱片", i.ToString(),
            Online: i % 3 != 0, Cloud: true, AddedAt: i)).ToList();
        tracks[1] = tracks[1] with { Title = "七里香", Artist = "周杰伦", Album = "八度空间" };
        tracks[5] = tracks[5] with { Title = "月亮代表我的心", Artist = "邓丽君" };
        var list = new MixList(MusicServices.Net, "100", "午后电台", tracks.Count, tracks);
        var library = new LibraryStore(folder);
        var content = library.Load();
        content.Lists.Add(list);
        library.Save(content);
        var w = new Widget(true, folder);
        try
        {
            var s = w.F.Shelf;
            s.Select(0, s.Library.Lists[0]);
            Check(await w.LibraryKeys(System.Windows.Input.Key.End, System.Windows.Input.ModifierKeys.None) &&
                s.KeyboardRow == 3563 && s.Target == s.Limit, "keyboard reaches the last track");
            Check(System.Windows.Automation.AutomationProperties.GetName(w.F).Contains("3564"), "screen reader receives selected song and row");
            await w.LibraryKeys(System.Windows.Input.Key.Home, System.Windows.Input.ModifierKeys.None);
            s.Filter = "zjl"; var time = Stopwatch.StartNew(); s.Refilter();
            Check(s.Count == 1 && s.Tracks.Single().Title == "七里香", "artist initials across 3564 rows, " + time.ElapsedMilliseconds + " ms");
            foreach (var word in new[] { "QLX", "bdkj", "七里", "月亮", "dlj" })
            {
                s.Filter = word; s.Refilter(); Check(s.Count == 1, "query " + word);
            }
            s.Filter = ""; s.Sort = SongSort.Added; s.Descending = true; s.Refilter();
            Check(s.Tracks[0] == tracks[^1] && s.List!.Songs[0] == tracks[0], "sort does not mutate playlist");
            s.Sort = SongSort.Original; s.Refilter();
            s.Target = s.Scroll = 100 * Shelf.Row;
            s.Select(); s.Select(0, s.Library.Lists[0]);
            Check(s.Scroll == 100 * Shelf.Row, "per-list scroll memory");
            var initial = s.List!;
            var partial = initial with { Songs = tracks.Take(30).ToList() };
            var fewer = partial with { Total = 30 };
            foreach (var next in new[] { partial, fewer })
            {
                await w.SyncLists(true, (mix, ct) => Task.FromResult(ImportReview.Compare(next, s.Library)));
                Check(s.List == initial && s.Library.Lists[0] == initial && w.SyncMessage.Contains("手动预览"), "sync skips partial and destructive changes");
            }
            await w.SyncLists(true, (mix, ct) => Task.FromResult(ImportReview.Compare(initial, s.Library)));
            Check(s.List!.Updated > 0 && s.Scroll == 100 * Shelf.Row, "background update preserves anchor and timestamps the list");
            w.P.RestoreQueue(tracks.Take(10).ToList(), 1, 0);
            w.AddToQueue(tracks[6], true);
            Check(w.P.CloudQueue![2] == tracks[6] && w.P.CurrentCloud == tracks[1], "insert next and keep selected item");
            Check(w.P.Queue!.Following(1, true) == 2, "play-next takes priority over shuffle");
            w.AddToQueue(tracks[1], false);
            w.OpenQueue();
            var expected = w.P.CloudQueue!.Count;
            await w.EditQueue(1, expected - 2);
            Check(w.P.CurrentCloud == tracks[1] && w.P.CloudIndex == expected - 2, "move selected occurrence past a duplicate");
            await w.EditQueue(0, null);
            Check(w.P.CurrentCloud == tracks[1] && w.P.CloudIndex == expected - 3, "remove earlier occurrence");
            w.LocateCurrent(); s.Scroll = s.Target;
            Check(s.IsQueue && s.ActiveIndex == expected - 3 && s.View == 5 * Shelf.Row, "locate current in five-row queue");
            Render(w, "queue");
            s.KeyboardRow = s.ActiveIndex;
            await w.LibraryKeys(System.Windows.Input.Key.Up, System.Windows.Input.ModifierKeys.Control);
            Check(w.P.CloudIndex == expected - 4, "keyboard queue reorder follows current occurrence");
            await w.LibraryKeys(System.Windows.Input.Key.Down, System.Windows.Input.ModifierKeys.Control);
            w.Save();
        }
        finally { w.Close(); }
        w = new Widget(true, folder);
        try
        {
            await w.Initialize();
            var s = w.F.Shelf;
            Check(w.P.CurrentCloud == tracks[1] && !w.P.Playing && w.P.CloudIndex == w.P.CloudQueue!.Count - 2, "saved queue resumes paused at exact duplicate");
            s.Select(0, s.Library.Lists[0]);
            Check(s.Scroll == 100 * Shelf.Row, "per-list scroll persists across restart");
            w.OpenQueue();
            await w.LibraryClick(29);
            Check(s.Confirm && s.Count > 0, "first clear asks for confirmation");
            await w.LibraryClick(29);
            Check(s.Count == 0 && w.P.Queue == null && !w.P.Playing, "explicit queue clear");
        }
        finally { w.Close(); }
        w = new Widget(true, folder);
        try
        {
            await w.Initialize();
            Check(w.P.Queue == null && w.F.Shelf.Library.Queue.Count == 0 && library.ReadOnly().Lists.Single().Songs.SequenceEqual(tracks),
                "clear persists while the original playlist survives unchanged");
        }
        finally { w.Close(); }
    }
}
