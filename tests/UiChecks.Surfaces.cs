using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using SonnyWave;

internal static partial class UiChecks
{
    static readonly double[] zooms = [.54, .8, 1, 1.25, 1.55];
    static int playerPoints, shelfPoints, playerLayouts, shelfStates, overlayLayouts;
    static readonly HashSet<int> seen = [];

    static Point[] Probes(Rect box)
    {
        var c = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
        return [c, new(box.Left + 2, c.Y), new(box.Right - 2, c.Y), new(c.X, box.Top + 2), new(c.X, box.Bottom - 2)];
    }

    static void Route(Widget w, Point point, int key, string screen, bool shelf)
    {
        var f = w.F;
        double z = f.CanvasScale;
        var host = new Point((point.X - f.Dock.Bounds.Left) * z, (point.Y + f.Shelf.Offset - f.Dock.Bounds.Top) * z);
        int actual = w.Hit(f.DesignPoint(host));
        if (actual != key || host.X < 0 || host.Y < 0 || host.X > f.ActualWidth || host.Y > f.ActualHeight ||
            !f.ContainsSurface(host) || VisualTreeHelper.HitTest(f, host)?.VisualHit != f)
            throw new InvalidOperationException($"{screen} {point} host {host} expected {key} got {actual}, bounds {f.ActualWidth} x {f.ActualHeight}");
        seen.Add(key);
        if (shelf) shelfPoints++; else playerPoints++;
    }

    static void PlayerTargets(Widget w)
    {
        var f = w.F;
        var s = f.Shelf;
        s.Open = false; s.Settle();
        f.Layout = PlayerLayout.Full;
        int frames = 0;
        foreach (int hz in new[] { 30, 60, 90, 120, 144, 240 })
        {
            f.Motion.Snap(false, false);
            for (int frame = 0; frame < 2 * hz; frame++)
            {
                bool change = frame < hz / 3 || frame >= hz / 2 && frame < hz * 4 / 3;
                f.Motion.Step(1d / hz, change, change, true, null);
                foreach (int key in new[] { UiKey.Disc, UiKey.Library, UiKey.Speaker, UiKey.Previous, UiKey.Play, UiKey.Next, UiKey.Seek })
                    Require(w.Hit(f.Target(key).Center) == key, "transition target " + key + " at " + frame);
                frames++;
            }
        }
        Console.WriteLine($"OK {frames} fractional morph frames, live controls through material reversals");
        foreach (var layout in Enum.GetValues<PlayerLayout>())
            foreach (bool cd in new[] { false, true })
                foreach (bool dark in new[] { false, true })
                    foreach (double zoom in zooms)
                    {
                        if (layout == PlayerLayout.HoverVinyl && cd) continue;
                        f.Layout = layout; f.Cd = cd; f.Dark = dark; f.Motion.Snap(cd, dark);
                        f.Controls = 1; f.VolumeLife = 2; f.VolumeLevel = w.CurrentLevel;
                        f.Dock.Reset(s);
                        if (f.VinylMode)
                        {
                            f.Dock.Step(.4, true, false, true);
                            f.Dock.Fit(new Rect(-40, -300, 1340, 1040), s, zoom);
                        }
                        var size = f.VinylMode ? f.Dock.Bounds.Size : new Size(f.DesignWidth, f.DesignHeight);
                        int width = (int)Math.Round(size.Width * zoom), height = (int)Math.Ceiling(size.Height * width / size.Width);
                        InteractionChecks.Render(f, width, height);
                        string id = $"{layout} cd={cd} dark={dark} scale={zoom}";
                        int count = 0;
                        foreach (int key in f.PlayerActions)
                        {
                            count++;
                            Record(PlayerName(layout), ActionName(key));
                            var button = f.Target(key);
                            foreach (var p in Probes(button.Box))
                                Route(w, f.VinylMode ? f.Card!.Value.Place(f.Part(key).Place(p)) : p, key, id, false);
                            Require(!w.ExpandOnDoubleClick(key), id + " rapid second press must stay on the same control");
                        }
                        Require(count == (f.VinylMode ? 8 : layout == PlayerLayout.Full ? 7 : layout == PlayerLayout.Mini ? 4 : 3), id + " missing buttons");
                        f.VolumeLife = 0;
                        if (layout == PlayerLayout.Full || f.VinylMode)
                        {
                            var gain = f.Target(UiKey.Gain).Center;
                            Require(w.Hit(f.VinylMode ? f.Card!.Value.Place(gain) : gain) != UiKey.Gain, id + " hidden volume");
                        }
                        f.Controls = 0;
                        Record(PlayerName(layout), ActionName(UiKey.Disc));
                        Require(w.Hit(new Point(f.X, f.Y)) == UiKey.Disc, id + " resting disc");
                        Require(!f.ContainsSurface(new Point(.1, .1)), id + " clear corner");
                        playerLayouts++;
                    }
        f.Dock.Reset(s);
        f.Layout = PlayerLayout.Full;
        f.Cd = f.Dark = false; f.Motion.Snap(false, false);
        Console.WriteLine($"OK {playerLayouts} player combinations, {playerPoints} center and edge probes, inactive gain and rapid second presses");
    }

    static void AuditShelf(Widget w, string screen, int width, int height, string? shot = null)
    {
        var f = w.F; var s = f.Shelf;
        var layout = s.Layout(w.P.Linked);
        ShelfInventory(s, layout);
        InteractionChecks.Render(f, width, height, shot);
        void At(Point p, int key)
        {
            var at = new Point(s.ShiftX + p.X * s.Scale, s.ShiftY + (s.Top + s.Slide + p.Y) * s.Scale);
            Route(w, at, key, screen, true);
        }
        foreach (var slot in layout.Controls)
        {
            var box = slot.Box;
            if (slot.Part == ShelfPart.Daily)
                box.Width = layout.Controls.Single(c => c.Part == ShelfPart.Listen).Box.Left - box.Left;
            foreach (var p in Probes(box)) At(p, slot.Enabled ? slot.Key : UiKey.Surface);
        }
        int first = (int)Math.Ceiling(s.Scroll / s.RowHeight);
        for (int i = first; i < Math.Min(first + LibraryViewModel.VisibleRows, s.Count); i++)
        {
            var box = ShelfLayout.Row(s, i);
            if (box.Bottom > s.Start + s.View + .01) continue;
            double y = box.Top + box.Height / 2;
            At(new Point(box.Left + 6, y), UiKey.Row(i));
            At(new Point(180, y), UiKey.Row(i));
            At(new Point(ShelfLayout.HeartX, y), s.Catalog || !s.Tracks[i].HasSource ? UiKey.Row(i) : s.ReadOnly ? UiKey.Surface : UiKey.Extra(i));
            At(new Point(ShelfLayout.ActionX, y), s.Catalog ? UiKey.Extra(i) : UiKey.Row(i));
        }
        if (s.Limit > 0)
        {
            var thumb = ShelfLayout.Thumb(s);
            At(new Point(thumb.Left + 1, thumb.Top + 2), UiKey.Scroll);
            At(new Point(thumb.Left + 1, thumb.Bottom - 2), UiKey.Scroll);
        }
        shelfStates++;
    }

    static async Task ShelfTargets(Widget w)
    {
        var f = w.F; var s = f.Shelf;
        s.Library = new MusicLibrary();
        var filtered = LibraryViewModel.LocalSelection(["first", "same", "missing", null, "same"], 4, x => x != "missing");
        Require(filtered.Index == 2 && filtered.Files.Count == 3, "duplicate local selection survives missing files");
        var songs = Enumerable.Range(1, 11).Select(i => new Song("秋日小径 " + i, "试音室", "晨间电台", i.ToString(),
            Online: i % 4 != 0, Cloud: true)).ToList();
        songs[4] = songs[1]; songs[3] = songs[3] with { Cloud = false };
        var net = new MixList(MusicServices.Net, "112", "秋日小径", songs.Count, songs);
        var qq = new MixList(MusicServices.QQ, "456", "周末的微风", 2, [new Song("生长", "试音室", "", "000ABC12345678"), songs[3]]);
        var album = qq with { Id = MusicServices.AlbumPrefix + "42" };
        var local = songs.Select(t => t with { Cloud = false, File = t.Id + ".wav" }).ToList();
        s.QueueItems = local;
        s.Library.Local.AddRange(local); s.Library.Liked.AddRange(local); s.Library.Recent.AddRange(local);
        s.Suggestions = Enumerable.Range(1, 7).Select(i => net with { Id = i.ToString(), Name = net.Name + " " + i }).ToList();
        s.Library.Lists.AddRange(s.Suggestions);
        s.Open = true; s.Fit(0, 600); s.Settle();
        using var session = new MusicAccount(new RecommendationChecks.Session());
        Require(await session.Verify(CancellationToken.None), "isolated rights fixture");
        foreach (bool dark in new[] { false, true })
        {
            f.Dark = dark; f.Motion.Snap(false, dark);
            void Check(string label) => AuditShelf(w, label, 570, 750);
            s.Select(); Check("home"); s.Busy = true; Check("busy home"); s.Busy = false;
            s.Status = "正在读取"; Check("home status"); s.Status = "";
            foreach (int tab in new[] { 1, 2, 3 }) { s.Select(tab); Check("tab " + tab); }
            s.Select(4); Check("queue");
            s.Confirm = true; Check("queue confirmation");
            w.P.WaitFor("QQ 音乐", "等待音乐播放"); Check("linked queue"); w.P.Independent();
            s.QueueItems = []; s.Refilter(); Check("empty queue");
            foreach (var key in new[] { System.Windows.Input.Key.Up, System.Windows.Input.Key.Down })
                Require(await w.LibraryKeys(key, System.Windows.Input.ModifierKeys.None), "empty list must not redirect to audio");
            s.WaitingForRights = true; Check("account queue");
            s.WaitingForRights = false; s.QueueItems = local;
            s.Select(5); Check("recommendations");
            var backIcon = new Point(56, s.Top + 34);
            var backCaption = new Point(104, s.Top + Shelf.Footer + 9);
            w.UpdateHover(backIcon);
            Require(s.HoverControl?.Part == ShelfPart.Back, "hover on back icon");
            w.StartControl(w.Hit(backIcon), backIcon);
            w.UpdateHover(backCaption);
            Require(s.HoverControl?.Part == ShelfPart.Footer && s.PressedControl?.Part == ShelfPart.Back, "distinct duplicate actions");
            await w.FinishControl(backCaption);
            Require(s.Picks && f.Down == UiKey.Outside, "release on other back target cancels press");
            s.Select(5, net); Check("suggested tracks");
            s.Select(6, net); Check("daily tracks");
            s.Select(0, net); Check("streaming");
            s.Access.Set(session); s.Refilter(); Check("account streaming");
            s.Access.Set(null); s.Refilter();
            s.Busy = true; Check("busy net"); s.Busy = false;
            s.Confirm = true; Check("remove");
            s.Select(0, qq); Check("qq");
            s.Busy = true; Check("busy qq"); s.Busy = false;
            s.ReadOnly = true; Check("read only");
            int liked = s.Library.Liked.Count;
            await w.LibraryClick(UiKey.Extra(0));
            Require(liked == s.Library.Liked.Count && s.Message.Contains("只读"), "read only commands");
            f.NoticeLife = 0; s.ReadOnly = false;
            s.Select(0, album); Check("album");
            s.Filter = "没有匹配的歌曲"; s.Refilter(); Check("empty results");
            s.Select(0, net);
            var cursor = new TrackPosition(false, 3, LibraryViewModel.Key(net), 4, songs.Count, songs[4]);
            Require(!s.CanToggle(1, cursor) && s.CanToggle(4, cursor) && !s.CanToggle(4, cursor with { Linked = true }),
                "duplicate occurrence must use exact queue position");
            s.Select(1);
            var sort = new Point(475, s.Top + 94);
            w.StartControl(UiKey.Sort, sort); s.Select(3);
            await w.FinishControl(sort);
            Require(f.Down == UiKey.Outside && s.Tab == 3 && s.Sort == SongSort.Original, "cancel press after view changed");
            s.KeyboardRow = 4;
            Require(await w.LibraryKeys(System.Windows.Input.Key.PageUp, System.Windows.Input.ModifierKeys.None) &&
                s.KeyboardRow == 0, "page-up from last row selects first");
        }
        using (var scope = new System.IO.StringWriter())
        {
            foreach (int key in typeof(UiKey).GetFields(BindingFlags.NonPublic | BindingFlags.Static)
                .Where(x => x.IsLiteral).Select(x => (int)x.GetRawConstantValue()!).Where(x => x >= 0))
                if (key != UiKey.Disc && !seen.Contains(key)) scope.Write(key + " ");
            Require(scope.ToString() == "", "uncovered controls " + scope);
        }
        s.Select(4);
        s.Scroll = s.Target = 2 * s.RowHeight;
        foreach (double z in zooms)
            foreach (double height in new[] { 480d, 600, 720, 920, 1440 })
                foreach (double proportion in new[] { 0d, .25, .50, .75, 1 })
                {
                    var room = height / z - f.DesignHeight;
                    if (room < 0) continue;
                    var above = room * proportion;
                    var h = s.FitForPlayer(above, room - above, z, f.DesignWidth, f.DesignHeight);
                    s.Settle();
                    Require(s.Offset <= above + .001 && h - s.Offset <= height / z - above + .001, "drawer escaped work area");
                    Require(s.Scale * z >= Math.Min(z, .80) - .001, "adaptive drawer too small");
                    var label = $"drawer {z:P0}, {height}, {proportion}";
                    if (s.Dock != null)
                    {
                        Require(f.DrawerReplacesPlayer && w.Hit(new Point(f.ButtonX(2), f.ButtonY)) != UiKey.Next,
                            "invisible background controls must not take input");
                        overlayLayouts++;
                    }
                    string? shot = z == 1.25 && height == 600 && proportion == .5 ? "ui-compact-queue" : null;
                    AuditShelf(w, label, (int)Math.Round(f.DesignWidth * z), (int)Math.Ceiling(h * z), shot);
                }
        s.Open = false; s.Fit(0, 600); s.Settle(); s.Select();
        s.Library = new MusicLibrary(); s.Suggestions = []; s.QueueItems = [];
        f.Dark = false; f.Motion.Snap(false, false);
        Console.WriteLine($"OK {shelfStates} list and screen states, {shelfPoints} probes including {overlayLayouts} compact placements, all declared UI actions");
    }
}
