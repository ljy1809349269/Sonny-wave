using System;
using System.Linq;
using System.Threading.Tasks;
using SonnyWave;
internal static class CloudChecks
{
    static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
        Console.WriteLine("OK " + message);
    }
    public static async Task Player(Widget w)
    {
        var store = new LibraryStore(AppStorage.Home);
        var lib = store.ReadOnly();
        var list = lib.Lists.Single(x => x.Service == PlaylistLinks.Net && x.Total == 3564);
        var s = w.F.Shelf; s.Library = lib; var p = w.P; p.SetVolume(0);
        w.Left = 2040; w.Top = 34;
        w.StartWidget(); await Task.Delay(260);
        Check(p.Cue(lib, null) && !p.Playing && p.CurrentCloud?.Online == true, "ready on startup, no autoplay");
        await p.Toggle();
        await Task.Delay(480);
        Check(p.Playing && p.Seconds > .15, "center button starts queued NetEase music");
        var queued = p.CurrentCloud; var count = p.CloudQueue!.Count;
        w.S.AutoConnect = false;
        w.SelectMode(true);
        double position = p.Seconds;
        Check(p.Linked && !p.Playing && position == 0, "link parks playing cloud audio");
        w.SelectMode(false);
        Check(!p.Linked && !p.Playing && p.Seconds > .15 && p.CurrentCloud == queued && p.CloudQueue?.Count == count, "independent queue and position retained");
        await p.Toggle();
        await Task.Delay(240);
        Check(p.Playing, "cloud resumes after link");
        await p.Toggle();
        w.Sync();
        w.ToggleLibrary(); await Task.Delay(800);
        await w.LibraryClick(100 + 2 * lib.Lists.IndexOf(list)); await Task.Delay(150);
        Console.WriteLine($"count={s.Count}, net={s.Net}, amount={s.Amount}, target={w.Height}, actual={w.F.ActualHeight}, scale={s.Scale}");
        Check(s.Count == 3564 && s.Net && s.Amount == 1 && w.F.ActualHeight >= 533, "desktop scale 80% and 3564 rows");
        int locked = s.Tracks.FindIndex(x => x.Online == false);
        await w.LibraryClick(100 + 2 * locked);
        var login = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().Single(x => x.Title.Contains("Sonny wave · 网易云音乐"));
        Check(s.Open && !p.Playing && login.IsVisible, "in-app login on restricted row");
        login.Close();
        int first = s.Tracks.FindIndex(x => x.Online == true);
        var name = s.Tracks[first].Title;
        _ = w.Dispatcher.InvokeAsync(() =>
        {
            var dialog = System.Windows.Application.Current.Windows.OfType<PanelWindow>().Single(x => x.Title.EndsWith("搜索网易云歌单"));
            var input = QuietChecks.Walk<System.Windows.Controls.TextBox>(dialog.Content as System.Windows.FrameworkElement
                ?? throw new InvalidOperationException("search window content")).Single();
            input.Text = name; dialog.DialogResult = true;
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await w.LibraryClick(19);
        Check(s.Filter == name, "search dialog accepts query");
        Check(s.Count >= 1 && s.Tracks.Any(x => x.Id == list.Songs[first].Id), "search");
        await w.LibraryClick(22); await w.LibraryClick(22);
        Check(s.Count == list.Songs.Count(x => x.Online == true), "playable filter");
        await w.LibraryClick(22);
        s.Target = s.Limit; w.Wake(); await Task.Delay(1500);
        Check(s.Hit(new System.Windows.Point(200, s.Top + s.Start + s.View - 15)) == 100 + 2 * (s.Count - 1), "last row reachable");
        s.Target = s.Scroll = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await w.LibraryClick(20);
        Console.WriteLine($"playback startup {clock.Elapsed.TotalSeconds:F2}s; playing {p.Playing}; art {p.Cover != null}; duration {p.Duration:F1}; queue {p.CloudQueue?.Count}");
        await Task.Delay(1200);
        Check(!s.Open && p.Playing && p.Seconds > .5 && p.Duration > 30 && p.CurrentCloud?.Id == list.Songs[first].Id, "first allowed track decoded, progressing, panel closed");
        Check(p.Cover != null && p.Bands!.Any(x => x > 0), "cover and decoded audio samples");
        await p.Toggle(); double at = p.Seconds; await Task.Delay(350);
        Check(!p.Playing && Math.Abs(p.Seconds - at) < .15, "pause");
        await p.Seek(.45); Check(Math.Abs(p.Seconds / p.Duration - .45) < .05, "seek");
        await p.Toggle();
        p.Repeat = true; await p.Seek(.999); await Task.Delay(950);
        Check(p.Playing && p.CloudIndex == 0 && p.Seconds < 4, "repeat single song");
        p.Repeat = false;
        await p.Skip(1); await Task.Delay(650);
        Check(p.Playing && p.CloudIndex == 1 && p.CurrentCloud?.Id != list.Songs[first].Id, "next, skip restricted");
        await p.Seek(.999);
        for (int i = 0; i < 100 && (p.CloudIndex == 1 || !p.Playing); i++) await Task.Delay(140);
        Check(p.Playing && p.CloudIndex == 2, "end of audio advances");
        await p.Skip(-1); Check(p.CloudIndex == 1 && p.Playing, "previous");
        p.Shuffle = true; await p.Skip(1); Check(p.CloudIndex != 1 && p.Playing, "shuffle playback");
        var old = p.Skip(1);
        await p.Open(0, false); await old;
        Check(!p.Playing && p.CloudQueue == null && p.Title == "Sea Glass", "stale online request cancelled on return to local");
    }
    public static async Task Layout(Widget w)
    {
        w.Width = 855; w.Height = 435; w.Left = 630;
        var screen = System.Windows.SystemParameters.WorkArea;
        w.Top = Math.Round(screen.Top + (screen.Height - w.Height) / 2);
        w.StartWidget(); await Task.Delay(350);
        var center = w.Top;
        w.ToggleLibrary(); await Task.Delay(900);
        var s = w.F.Shelf;
        Console.WriteLine($"expanded {w.F.ActualWidth} x {w.F.ActualHeight}, anchor moved {w.Top + s.Offset * 1.5 - center:F2}, partial row {s.View % Shelf.Row:F1}");
        w.ToggleLibrary(); await Task.Delay(750);
        Console.WriteLine($"collapsed moved {w.Top - center:F2}");
        if (Math.Abs(w.Top - center) > .5 || s.View % Shelf.Row != 0) throw new Exception("drawer shifted / partial row");
        for (int i = 0; i < 5; i++)
        {
            w.Sync();
            w.ToggleLibrary();
            await Task.Delay(160);
            if (w.F.ActualHeight < 700) throw new Exception("opening during render clipped");
            w.ToggleLibrary();
            await Task.Delay(550);
        }
        Check(Math.Abs(w.Top - center) < .5, "5 repeated opens during pending renders");
    }
    public static async Task<int> Repair(bool save)
    {
        var store = new LibraryStore(AppStorage.Home);
        var lib = store.ReadOnly();
        var item = lib.Lists.Single(x => x.Service == PlaylistLinks.Net && x.Total == 3564);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var updated = await PlaylistLinks.Read(item.Page);
        Console.WriteLine($"Online metadata {updated.Songs.Count}/{updated.Total}, distinct {updated.Songs.Select(x => x.Id).Distinct().Count()}, known public {updated.Songs.Count(x => x.Online == true)}, limited {updated.Songs.Count(x => x.Online == false)}, unknown {updated.Songs.Count(x => x.Online == null)}, art {updated.Songs.Count(x => x.Art?.Length > 0)} in {timer.Elapsed.TotalSeconds:F2}s");
        if (updated.Songs.Count != updated.Total || updated.Songs.Count != item.Total || updated.Songs.Select(x => x.Id).Distinct().Count() != item.Total || !item.Songs.All(a => updated.Songs.Any(x => x.Id == a.Id))) return 1;
        if (save)
        {
            if (System.Diagnostics.Process.GetProcessesByName("Sonny wave").Length > 0) throw new Exception("close player before repair");
            var current = store.Load();
            var at = current.Lists.FindIndex(x => x.Service == item.Service && x.Id == item.Id);
            if (at < 0 || current.Lists[at].Songs.Count != item.Songs.Count || item.Songs.Count == item.Total) return 2;
            current.Lists[at] = current.Match(updated);
            store.Save(current);
            Console.WriteLine("Saved and verified order " + store.ReadOnly().Lists[at].Songs.Select(x => x.Id).SequenceEqual(updated.Songs.Select(x => x.Id)));
        }
        return 0;
    }
}
