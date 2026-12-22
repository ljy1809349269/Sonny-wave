using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static partial class UiChecks
{
    static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    static void Layout(PanelWindow window)
    {
        var root = (FrameworkElement)window.Content;
        var size = new Size(window.Width, window.Height);
        root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
    }

    static void Regressions(Widget w)
    {
        var s = w.F.Shelf;
        s.Fit(0, 600); s.Open = true; s.Settle();
        var errors = new List<string>();
        void Probe(bool ok, string message)
        {
            Console.WriteLine((ok ? "OK " : "FAILED ") + message);
            if (!ok) errors.Add(message);
        }
        int At(int x, int y) => s.Hit(new Point(x, s.Top + y));
        Probe(At(198, 126) == 9 && At(360, 126) == 9, "empty space between tabs never switches pages");
        Probe(At(346, 35) == 9 && At(201, 49) == 9, "blank header padding cannot open an account");
        Probe(At(281, 73) == 9 && At(288, 84) == 9, "recommendation cards separated by a non-clickable gutter");
        s.QueueItems = Enumerable.Range(1, 24).Select(i => new Song($"Track {i}", "Test", "Room", i.ToString(), "fixture.wav")).ToList();
        s.Select(4); s.Scroll = s.Target = 5 * s.RowHeight;
        var extent = s.View * s.View / (s.View + s.Limit);
        var point = new Point(536, s.Top + s.Start + (s.View - extent) * s.Scroll / s.Limit + 3);
        double held = s.Scroll;
        w.StartControl(w.Hit(point), point);
        Probe(Math.Abs(held - s.Scroll) < .001, "grabbing the top of the scroll thumb preserves its grab offset");
        w.CancelPress();
        s.Select(); s.Open = false; s.Settle();
        var c = new Widget.SettingsCenter(w);
        try
        {
            c.Select(7); Layout(c.Win);
            c.Select(6); Layout(c.Win);
            Probe(!QuietChecks.Walk<Button>((FrameworkElement)c.Win.Content).Any(x => Equals(x.Content, "导出诊断")),
                "previous settings page stops accepting input while storage is loading");
        }
        finally { c.Win.Close(); }
        Require(errors.Count == 0, $"{errors.Count} UI failures");
    }

    static async Task Confirmation(Widget w)
    {
        var s = w.F.Shelf;
        var track = new Song("晨光", "试音室", "", "900", Cloud: true, Online: true);
        var original = new MixList(MusicServices.Net, "93212", "远方", 1, [track]);
        s.Library = new MusicLibrary();
        s.Library.Lists.Add(original);
        s.Select(0, original);
        s.Open = true; s.Fit(0, 600); s.Settle();
        await w.LibraryClick(UiKey.Remove);
        Require(s.Confirm && s.Library.Lists.Count == 1, "removal requires confirmation");
        var updated = original with { Name = "远方 · 已更新" };
        await w.SyncLists(true, (_, _) => Task.FromResult(ImportReview.Compare(updated, s.Library)));
        Require(s.List?.Name == updated.Name && !s.Confirm, "playlist replaced by sync must invalidate remove confirmation");
        await w.LibraryClick(UiKey.Remove);
        Require(s.Confirm && s.Library.Lists.Count == 1, "new playlist has its own confirmation");
        bool handled = await w.LibraryKeys(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None);
        Require(handled && s.Open && !s.Confirm && s.Status == "", "Escape dismisses confirmation before closing the library");
        await w.LibraryClick(UiKey.Remove);
        w.StartControl(UiKey.Surface, default);
        Require(!s.Confirm && s.Status == "", "blank glass cancels a pending removal");
        await w.LibraryClick(UiKey.Remove);
        w.StartControl(UiKey.Play, default);
        w.CancelPress();
        Require(!s.Confirm && s.Library.Lists.Count == 1, "other player actions disarm playlist removal");
        await w.LibraryClick(UiKey.Remove);
        await w.LibraryClick(UiKey.Remove);
        Require(s.Home && !s.Confirm && s.Library.Lists.Count == 0, "a deliberate second press removes just the fixture");
        s.QueueItems = [track]; s.Select(4);
        await w.LibraryClick(UiKey.Clear);
        Require(s.Confirm && s.Count == 1, "clear confirmation armed");
        s.Refilter();
        Require(!s.Confirm && s.Count == 1, "queue refresh cancels clear confirmation");
        s.QueueItems.Clear(); s.Select(); s.Open = false; s.Settle();
        Console.WriteLine("OK confirmation lifecycle, automatic refresh, Escape, background and competing actions");
    }

    internal static async Task Run(Widget w)
    {
        w.S.AutoConnect = false;
        w.P.SetMuted(true); w.P.SetVolume(0);
        Regressions(w);
        await Confirmation(w);
        PlayerTargets(w);
        Feedback(w);
        await ShelfTargets(w);
        await Tools(w);
        SaveInventory();
    }
}
