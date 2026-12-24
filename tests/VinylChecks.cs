using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

internal static class VinylChecks
{
    static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }
    static void Check(bool ok, string name)
    {
        Require(ok, name);
        Console.WriteLine("OK " + name);
    }

    static void Geometry()
    {
        int poses = 0, targets = 0;
        var sides = new int[4];
        Rect[] screens = [new(0,0,1920,1040), new(-1280,-70,1280,674), new(1320,-400,816,1398),
            new(47,36,1024,720), new(-450,0,754,495), new(0,0,640,408)];
        var f = new VinylDock();
        var s = new Shelf { Open = true };
        f.Step(.2, true, true, true);
        foreach (var area in screens)
        foreach (double zoom in new[] { .54, .8, 1, 1.25, 1.55 })
        foreach (double x in new[] { 0, .07, .25, .5, .75, .93, 1 })
        foreach (double y in new[] { 0, .07, .25, .5, .75, .93, 1 })
        {
            var size = new Size(248 * zoom, 248 * zoom);
            var origin = DesktopGeometry.Restore(new ScreenLocation("test", x, y), area, size);
            var bounds = area;
            bounds.Offset(-origin.X, -origin.Y);
            bounds.Scale(1/zoom, 1/zoom);
            f.Fit(bounds, s, zoom);
            bounds.Inflate(.001,.001);
            var info = f.Info!.Value;
            var list = s.Dock!.Value;
            // Rect.Union can reconstruct 248 as 247.99999999999994.
            var host = Rect.Inflate(f.Bounds, .000001, .000001);
            Require(bounds.Contains(info.Box) && bounds.Contains(list.Box) &&
                host.Contains(info.Box) && host.Contains(list.Box) && host.Contains(VinylDock.Rest),
                $"clipped layout {bounds} {info} {list} host={f.Bounds}");
            Require(info.Scale is > 0 and <= 1 && list.Scale is > 0 and <= 1, "invalid scale");
            Require(info.Scale*zoom >= .53999 && list.Scale*zoom >= .53999,"controls too small");
            if (area == screens[0] && zoom == 1)
            {
                if (x == .5 && y == 0) Require(info.Side == VinylSide.Down, "top edge");
                if (x == .5 && y == 1) Require(info.Side == VinylSide.Up, "bottom edge");
                if (x == 0 && y == .5) Require(info.Side == VinylSide.Right, "left edge");
                if (x == 1 && y == .5) Require(info.Side == VinylSide.Left, "right edge");
            }
            sides[(int)info.Side]++;
            foreach (var amount in new[] { .15, .44, .81, 1 })
            {
                s.Amount = amount;
                var frame = info.At(amount);
                Point a = new(174,166);
                Require((frame.Map(frame.Place(a)) - a).Length < .001, "card coordinate drift");
                var p = s.Frame!.Value.Place(new Point(514 - 19, 34));
                Require(s.Hit(s.Map(p)) == 10, "list close control");
                targets += 2;
            }
            poses++;
        }
        Check(sides.All(count => count > 0), $"{poses} placements on six work areas including taskbars, portrait and negative coordinates, {targets} animated targets");
    }

    static void StableHost(Widget w)
    {
        var f = w.F;
        w.SetLayout(PlayerLayout.HoverVinyl);
        int resized = 0, interrupted = 0, frames = 0, rendered = 0;
        double error = 0;
        foreach (var zoom in new[]{.54,.8,1,1.25,1.55})
        {
            w.Zoom(zoom);
            w.Home();
            var at = w.PlayerOrigin;
            var original = new Rect(w.Left,w.Top,w.Width,w.Height);
            var size = original.Size;
            f.Measure(size); f.Arrange(new Rect(size)); f.UpdateLayout();
            var before = original;
            int cycleFrame = 0;
            void Frame(VinylHover over)
            {
                w.AdvancePanels(1d/120,over);
                var host = new Rect(w.Left,w.Top,w.Width,w.Height);
                if (host != before) resized++;
                // A render can observe the new offsets before WM_SIZE and
                // WPF measure/arrange catch up. Check that frame as well.
                var disc = host.TopLeft + (new Point(124,124)-f.Dock.Bounds.TopLeft)*f.CanvasScale;
                error = Math.Max(error,(disc-(at+new Vector(124,124)*zoom)).Length);
                before = host;
                if (zoom == 1 && ++cycleFrame <= 220)
                {
                    f.InvalidateVisual(); f.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(host.Width),(int)Math.Ceiling(host.Height),
                        96,96,PixelFormats.Pbgra32);
                    bitmap.Render(f);
                    var center = disc - host.TopLeft;
                    var row = new int[161];
                    bitmap.CopyPixels(new Int32Rect((int)center.X-80,(int)center.Y+18,row.Length,1),row,row.Length*4,0);
                    Require(row.All(px => (uint)px >> 24 > 220), "missing disc pixels during hover");
                    rendered++;
                }
                if (host.Size != f.RenderSize)
                {
                    f.Measure(host.Size); f.Arrange(new Rect(host.Size)); f.UpdateLayout();
                }
                frames++;
            }
            Require(RestingSurface(w),"reserved panel intercepted an idle click");
            var blank = f.Dock.CardSlot!.Value.Place(new Point(174,104));
            Require(!w.DragHandle(w.Hit(blank),blank),"invisible backing surface can still begin a drag");
            for(int i=0;i<120;i++) Frame(true);
            var card = f.Dock.Info!.Value;
            var direction = f.Pose.Direction;
            for(int i=0;i<100;i++) Frame(false);
            Require(!f.CardVisible && f.Dock.Info == null, "card still visible");
            // Head toward the glass just after the opening starts.
            for(int i=0;i<6;i++) Frame(true);
            for(int i=0;i<6;i++)
            {
                var gap = new Point(124,124)+direction*114;
                Frame(f.VinylHoverAt(gap,new Point(),1,1,f.InCard(gap)));
            }
            var inside = card.Place(new Point(174,104));
            for(int i=0;i<80;i++) Frame(f.VinylHoverAt(inside,new Point(),1,1,f.InCard(inside)));
            if (f.CardAmount != 1) interrupted++;
            for(int i=0;i<90;i++) Frame(false);
        }
        Console.WriteLine($"hover frames={frames} rendered={rendered} host changes={resized} max stale-layout offset={error:F2} interrupted crossings={interrupted}");
        Require(resized == 0 && rendered == 220 && error < .001 && interrupted == 0,"hover changed host or lost early crossing");
        w.Zoom(1);
    }

    static void StationaryPointer(Widget w)
    {
        w.SetLayout(PlayerLayout.HoverVinyl);
        var f = w.F;
        int rebounds = 0, resizes = 0, cases = 0, recoveries = 0;
        Rect[] work = [new(-25,-300,1300,770),new(-1026,-300,1300,770),
            new(-400,-30,1080,850),new(-400,-587,1080,850)];
        foreach (var area in work)
        foreach (int hz in new[] {30,60,120,144,240})
        foreach (bool off in new[] {false,true})
        {
            var d = f.Dock;
            d.Reset(f.Shelf);
            bool changed = false;
            Point origin = new(-722.5,171.75);
            double zoom = 1, dpi = 1;
            void Tick(Point p, bool routed)
            {
                bool expanded = d.Info != null;
                var cursor = new Point(Math.Round((origin.X + p.X*zoom)*dpi),Math.Round((origin.Y + p.Y*zoom)*dpi));
                var hover = f.VinylHoverAt(cursor,origin,dpi,zoom,routed);
                d.Step(1d/hz,hover,false,off);
                changed = expanded != (d.Open || d.Amount > 0);
                if (changed) d.Fit(area,f.Shelf);
            }
            Point center = new(124,124);
            // A change in the routed surface can invalidate the previous hit
            // while the cursor is motionless on the disc.
            for (int i=0;i<hz;i++)
            {
                Tick(center,!changed);
                if (changed) resizes++;
            }
            for (int i=0;i<hz;i++) Tick(center,true);
            var direction = f.Pose.Direction;
            var gap = center + direction * 115;
            Require(!f.OverRestingTarget(gap),"fixture misses gap");
            for (int i=0;i<3*hz;i++)
            {
                bool opened = d.Open;
                Tick(gap,f.InCard(gap));
                if (!opened && d.Open) rebounds++;
            }
            Require(!d.Open && d.Info == null && d.Bounds.Contains(VinylDock.Rest) && !f.InCard(gap),"gap retained visible card after close");
            cases++;
            foreach (double z in new[]{.54,.8,1,1.25,1.55})
            foreach (double scale in new[]{1,1.25,1.5,2})
            {
                zoom = z; dpi = scale;
                d.Reset(f.Shelf);
                int changes = 0;
                // Only the smaller host receives an enter, even though
                // the physical pointer never moves. There must be no loop.
                var rim = center + direction * 105;
                for (int i=0;i<2*hz;i++)
                {
                    Tick(rim,d.Info == null);
                    if (changed) changes++;
                }
                Require(changes == 2 && d.Info == null,"host size restarted hover");
                for (int i=0;i<hz;i++) Tick(center,true);
                Require(d.Amount == 1 && d.Open,"real movement did not re-arm");
                var card = d.Info!.Value.Place(new Point(174,104));
                for (int i=0;i<hz/10;i++) Tick(gap,false);
                for (int i=0;i<hz;i++) Tick(card,f.InCard(card));
                Require(d.Amount == 1 && d.Open,"crossing to card closed it");
                for (int i=0;i<hz;i++) Tick(new Point(-120,-180),false);
                Require(!d.Open && d.Info == null,"true leave did not close");
                recoveries++;
            }
        }
        f.Dock.Reset(f.Shelf);
        Console.WriteLine($"stationary cases={cases} card changes={resizes} gap reopens={rebounds} scaled recoveries={recoveries}");
        Require(resizes == cases && rebounds == 0,"stationary cursor caused repeated hover");
    }

    static void Choreography(Widget w)
    {
        var f=w.F;
        w.SetLayout(PlayerLayout.HoverVinyl);
        var s=f.Shelf;
        int poses=0, routed=0, reversals=0;
        Rect[] work = [new(-25,-300,1300,770),new(-1026,-300,1300,770),
            new(-400,-30,1080,850),new(-400,-587,1080,850),new(-15,-775,950,1050)];
        foreach (var rect in work)
        foreach (double rate in new[] {30d,60,120,144})
        {
            f.Dock.Reset(s);
            double previous = 0;
            for(int n=0;n<rate*2.6;n++)
            {
                double time=n/rate;
                bool over=time < .69 || time is >= .81 and < 1.61;
                f.Dock.Step(1/rate,over,false,false);
                if (f.Dock.Info==null && f.Dock.Open) f.Dock.Fit(rect,s);
                double phase=f.Dock.Amount;
                Require(Math.Abs(phase-previous) <= 1/rate/.167 + .0001,"jumped timeline");
                if (time >= .81 && phase < 1 && phase > previous) reversals++;
                previous=phase;
                if (!f.CardVisible) continue;
                var card = f.Card!.Value;
                var pose = f.Pose;
                var clip = pose.Mask();
                var text = f.Part(-1);
                if (text.Opacity > .05)
                    foreach (var p in new[] {new Point(24,21),new Point(231,21),new Point(24,45),new Point(231,45)})
                        Require(clip.FillContains(text.Place(p)), $"title clipped {card.Side} {phase} {p}");
                foreach(int key in new[] {0,1,2,3,5,6,26})
                {
                    var part=f.Part(key);
                    var p=card.Place(part.Place(part.Pivot));
                    if (!part.Ready) { Require(w.Hit(p)!=key,"ghost action"); continue; }
                    Require(clip.FillContains(part.Place(part.Pivot)) && w.Hit(p)==key,
                        $"missing target {key} {card.Side} {phase}");
                    routed++;
                }
                poses++;
            }
            Require(!f.Dock.Open && f.Dock.Amount==0,$"motion never settled at {rate} Hz: {f.Dock.Amount}");
        }
        f.Dock.Reset(s);
        w.SetLayout(PlayerLayout.Full);
        Check(reversals>100, $"{poses} poses, {routed} moving controls across 30/60/120/144 Hz and mid-motion reversals");
    }

    static void Restore()
    {
        string root=Path.GetFullPath(Path.Combine(".check","vinyl-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var w = new Widget(true,root);
        Point origin;
        try
        {
            w.S.AutoConnect=false;
            w.SetLayout(PlayerLayout.HoverVinyl);
            w.Zoom(1.25);
            w.Home();
            origin=w.PlayerOrigin;
            Advance(w,true,55);
            w.Save();
            var during=new SettingsStore(root).Load();
            Require((new Point(during.Left,during.Top)-origin).Length<.01,"saved enlarged window instead of vinyl");
            w.OpenQueue();
            Advance(w,true,60);
            Require((w.PlayerOrigin-origin).Length<.01 && w.Width>w.PlayerSize.Width,"list anchor");
        }
        finally { w.Close(); }
        var reopened=new Widget(true,root);
        try
        {
            Check((origin-reopened.PlayerOrigin).Length<.01 && reopened.F.VinylMode && !reopened.F.Cd &&
                RestingSurface(reopened) &&
                reopened.F.Dock.Info==null && reopened.S.Zoom==1.25 && !reopened.F.Shelf.Open,
                "restart while queue open restores only the disc at its saved position and zoom");
        }
        finally { reopened.Close(); }
    }

    static bool RestingSurface(Widget w)
    {
        var f = w.F;
        var b = f.Dock.Bounds;
        if (f.Dock.CardSlot is not { } slot || f.CardVisible || f.Dock.Info != null ||
            Math.Abs(w.Width-b.Width*w.S.Zoom) > .01 || Math.Abs(w.Height-b.Height*w.S.Zoom) > .01) return false;
        var size = new Size(w.Width,w.Height);
        f.Measure(size); f.Arrange(new Rect(size)); f.InvalidateVisual(); f.UpdateLayout();
        for (int y=4; y<VinylDock.CardHeight; y+=16)
        for (int x=4; x<VinylDock.CardWidth; x+=16)
        {
            var blank = slot.Place(new Point(x,y));
            if (f.Target(UiKey.Disc).Contains(blank)) continue;
            var local = new Point((blank.X-b.X)*f.CanvasScale,(blank.Y-b.Y)*f.CanvasScale);
            if (f.ContainsSurface(local) || VisualTreeHelper.HitTest(f,local) != null) return false;
        }
        return f.ContainsSurface(new Point((124-b.X)*f.CanvasScale,(124-b.Y)*f.CanvasScale));
    }

    static void Paint(Face f, int width, int height)
    {
        f.Measure(new Size(width,height)); f.Arrange(new Rect(0,0,width,height));
        f.InvalidateVisual(); f.UpdateLayout();
    }

    static void Advance(Widget w, bool over, int count)
    {
        for (int i = 0; i < count; i++) w.AdvancePanels(1d/60,over);
    }

    static Point Route(Widget w, Point point, int key)
    {
        var f = w.F;
        var local = new Point((point.X - f.Dock.Bounds.X) * f.CanvasScale, (point.Y - f.Dock.Bounds.Y) * f.CanvasScale);
        Require(f.ContainsSurface(local) && VisualTreeHelper.HitTest(f, local)?.VisualHit == f &&
            w.Hit(f.DesignPoint(local)) == key, $"route {point} expected {key} got {w.Hit(f.DesignPoint(local))}");
        return f.DesignPoint(local);
    }

    static async Task Click(Widget w, Point p, int key)
    {
        Point at = Route(w,p,key);
        w.StartControl(key,at);
        await w.FinishControl(at);
        Require(w.F.Down == -1, "stuck press");
    }

    static int SampleCard(Widget w)
    {
        var f = w.F;
        Paint(f, (int)Math.Round(w.Width), (int)Math.Round(w.Height));
        var card = f.Card!.Value;
        for (int i = 0; i < 3; i++) Route(w, card.Place(new Point(f.ButtonX(i), f.ButtonY)), i);
        Route(w, card.Place(new Point(174, f.ProgressY)), 3);
        Route(w, card.Place(f.LibraryButton), 5);
        Route(w, card.Place(new Point(283,36)), 26);
        Route(w, card.Place(f.Speaker), 6);
        Route(w, card.Place(new Point(80, 30)), 9);
        Route(w, new Point(124,124), 4);
        return 9;
    }

    static async Task Interaction(Widget w)
    {
        var f = w.F;
        var s = f.Shelf;
        w.S.AutoConnect = false;
        w.P.SetMuted(true); w.P.SetVolume(0);
        var center = new Widget.SettingsCenter(w);
        try
        {
            center.Select(1);
            var page = (FrameworkElement)center.Win.Content;
            page.Measure(new Size(center.Win.Width, center.Win.Height));
            page.Arrange(new Rect(0,0,center.Win.Width,center.Win.Height)); page.UpdateLayout();
            var control = QuietChecks.Walk<Button>(page).Single(t => Equals(t.Content,"悬停黑胶"));
            Require(control.ActualWidth >= 64, "settings option width");
            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,control));
            Require(w.F.VinylMode && w.S.Layout == PlayerLayout.HoverVinyl && !w.F.Cd,"settings action");
            w.Switch();
            Require(w.F.Cd && w.S.Layout == PlayerLayout.Disc, "switch to CD");
            foreach (var tray in new[] { false, true })
            {
                var sub = w.MainMenu(tray).Items.OfType<MenuItem>().Single(i => Equals(i.Header,"组件形态"));
                var option = sub.Items.OfType<MenuItem>().Single(i => Equals(i.Header,"悬停黑胶"));
                option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,option));
                Require(f.VinylMode && !f.Cd, "menu switches to vinyl");
            }
        }
        finally { center.Win.Close(); }
        f.Motion.Snap(false,false);
        var legacy = SettingsStore.Parse("{\"Layout\":2,\"Cd\":true}"u8.ToArray());
        var restored = SettingsStore.Parse("{\"Layout\":3,\"Cd\":true}"u8.ToArray());
        Check(legacy.Layout == PlayerLayout.Disc && legacy.Cd && restored.Layout == PlayerLayout.HoverVinyl && !restored.Cd,
            "settings and both menus select vinyl, legacy CD remains intact");
        w.Home();
        var original = w.PlayerOrigin;
        int hits = 0;
        Advance(w,true,1); Advance(w,false,30);
        Require(RestingSurface(w), "accidental pass");
        double prev = 0;
        for (int i = 0; i < 60; i++)
        {
            w.AdvancePanels(1d/60,true);
            Require(f.Dock.Amount >= prev && f.Dock.Amount - prev < .16 && (w.PlayerOrigin-original).Length < .001, "opening jumped");
            prev = f.Dock.Amount;
            if (prev == 1 && i%3 == 0) hits += SampleCard(w);
            else if (prev is > 0 and < 1)
            {
                Require(w.Frames.Transition,"spring cadence");
                Paint(f,(int)Math.Round(w.Width),(int)Math.Round(w.Height));
                foreach (int key in new[] { 0,1,2,3,5,6,26 })
                {
                    var part = f.Part(key);
                    var position = f.Card!.Value.Place(part.Place(part.Pivot));
                    if (part.Ready && f.InCard(position)) { Route(w,position,key); hits++; }
                    else if (w.Hit(position) == key) throw new InvalidOperationException("unpainted button");
                }
            }
        }
        Require(prev == 1 && !w.Frames.Transition && !s.Open, "idle did not open into song card");
        var corner = new Point(.1,.1);
        Require(!f.ContainsSurface(corner) && VisualTreeHelper.HitTest(f,corner) == null, "transparent margin");
        var gap = new Point(124,124) + f.Pose.Direction * 114;
        for (int i=0;i<9;i++) HoverResponseChecks.Tick(w,gap,1d/60);
        Advance(w,true,3);
        Require(f.Dock.Amount == 1, "lost while crossing gap");
        Advance(w,false,6);
        Require(!f.Dock.Open && f.Dock.Amount is > 0 and < 1, "clear exit did not withdraw");
        prev = f.Dock.Amount;
        w.AdvancePanels(.005, true);
        Require(Math.Abs(f.Dock.Amount - prev) < .09, "rapid reversal snapped");
        Advance(w,true,45);
        for (int i=0;i<6;i++)
        {
            w.Zoom(new[] { .54, .8, 1, 1.25, 1.55, .8 }[i]);
            hits += SampleCard(w);
        }
        Check(f.Dock.Amount == 1 && !w.F.Cd, $"dwell, transparent margins, crossing, reversal and zoom with {hits} WPF hit tests");

        await w.P.Open(0, false, 10);
        w.Sync();
        var card = f.Card!.Value;
        var start = card.Place(new Point(f.ProgressStart, f.ProgressY));
        w.StartControl(3, start);
        Advance(w,false,70);
        Require(f.Dock.Open && f.Seeking < .001, "seek vanished during capture");
        await w.FinishControl(card.Place(new Point((f.ProgressStart + f.ProgressEnd) / 2, f.ProgressY)));
        Check(!w.P.Playing && w.P.Duration > 45 && Math.Abs(w.P.Seconds - w.P.Duration / 2) < .1,
            "paused seek lands at 50 percent while pointer is away");
        f.VolumeLife = 2;
        Route(w, card.Place(new Point(150,Face.CardVolumeY)),7);
        f.VolumeLife = 0;
        await Click(w,card.Place(new Point(174,166)),1);
        Require(w.P.Playing && w.P.Muted && w.P.Volume == 0, "muted preview start");
        await Click(w,card.Place(new Point(174,166)),1);
        Check(!w.P.Playing && w.P.Muted, "card plays and pauses isolated built-in music");
        var at = w.PlayerOrigin;
        await Click(w,card.Place(new Point(283,36)),26);
        Advance(w,false,105);
        Require(s.Open && s.IsQueue && s.Amount == 1 && s.Dock != null && !f.CardVisible, "queue switch");
        Paint(f,(int)Math.Round(w.Width),(int)Math.Round(w.Height));
        var close = s.Frame!.Value.Place(new Point(514-19,34));
        await Click(w, close,10);
        Advance(w,true,63); SampleCard(w);
        await Click(w,f.Card!.Value.Place(f.LibraryButton),5);
        Advance(w,true,50);
        Require(s.Open && s.Home && s.Dock != null, "library did not leave queue");
        Paint(f,(int)Math.Round(w.Width),(int)Math.Round(w.Height));
        var list = s.Frame!.Value;
        Route(w,list.Place(new Point(84,80)),34);
        Route(w,list.Place(new Point(332,80)),36);
        await Click(w, list.Place(new Point(514-19,34)),10);
        Advance(w,false,100);
        Check(!s.Open && s.Dock == null && f.Dock.Info == null && (w.PlayerOrigin - at).Length < .001 &&
            RestingSurface(w),
            "queue and library stay open while browsing, daily entries respond, resting bounds and anchor restored");
        w.S.Motion = MotionQuality.Off;
        w.AdvancePanels(.2,true);
        Require(f.Dock.Amount == 1, "static open");
        w.StartControl(3,f.Card!.Value.Place(new Point(160,f.ProgressY)));
        w.OpenQueue(); w.AdvancePanels(.2,false);
        Require(f.Down < 0 && f.Seeking == null, "opening a list kept a stale gesture");
        w.StartControl(21,new Point());
        w.SetLayout(PlayerLayout.Mini);
        Require(f.Down < 0, "changing layouts kept the scrollbar captured");
        w.AdvancePanels(.2,false);
        Require(f.Layout == PlayerLayout.Mini && f.Dock.Info == null && s.Dock == null && w.Width == w.PlayerSize.Width,
            "switch layout from open queue");
        w.S.Motion = MotionQuality.Smooth;
        w.SetLayout(PlayerLayout.HoverVinyl);
        Check(!w.IsVisible && w.DesktopHandle == 0 && new WindowInteropHelper(w).Handle == IntPtr.Zero &&
            !w.Frames.Running && !w.P.Playing, "no visible window, system input or external client needed");
    }
    internal static async Task Endurance(Widget w)
    {
        var f = w.F;
        var queue = w.P.Queue;
        w.SetLayout(PlayerLayout.HoverVinyl);
        var origin = w.PlayerOrigin;
        Advance(w,true,40);
        DragChecks.WhilePlaying(w);
        Advance(w,true,40);
        SampleCard(w);
        await Click(w, f.Card!.Value.Place(new Point(283,36)),26);
        Advance(w,false,64);
        Paint(f,(int)Math.Round(w.Width),(int)Math.Round(w.Height));
        var list = f.Shelf.Frame!.Value;
        Route(w,list.Place(new Point(462-19,94)),27);
        await Click(w,list.Place(new Point(514-19,34)),10);
        Advance(w,false,110);
        Require(f.Dock.Info == null && f.Shelf.Dock == null && (w.PlayerOrigin-origin).Length < .001 &&
            w.P.Muted && w.P.Playing && w.P.Queue == queue && !w.IsVisible && !w.Frames.Running, "vinyl cycle changed playback or position");
        w.SetLayout(PlayerLayout.Full);
    }

    internal static async Task Run(Widget w)
    {
        Geometry();
        StationaryPointer(w);
        StableHost(w);
        Choreography(w);
        Restore();
        await Interaction(w);
        VinylPreview.Stills(w);
    }
}
