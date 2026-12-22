using System;
using System.Runtime.InteropServices;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SonnyWave;

internal static class DragChecks
{
    static void Require(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }
    static void Cadence()
    {
        int frames = 0;
        foreach (var rate in new[] { 60, 75, 90, 120, 144, 165, 240 })
        foreach (var quality in Enum.GetValues<MotionQuality>())
        {
            var pacer = new FramePacer();
            int steady = 0;
            for (int i = 0; i < rate * 2; i++)
            {
                var stamp = TimeSpan.FromSeconds((double)i/rate);
                if (pacer.Take(stamp, quality, false, false)) steady++;
                Require(!pacer.Take(stamp, quality, false, false), "duplicate normal frame");
            }
            Require(Math.Abs(steady - (quality == MotionQuality.Economy ? 60 : 120)) < 2, $"steady cadence {rate} {quality} {steady}");
            for (int i = rate * 2; i < rate * 4; i++)
            {
                var stamp = TimeSpan.FromSeconds((double)i/rate);
                Require(pacer.Take(stamp, quality, false, true), "drag delayed by animation budget");
                Require(!pacer.Take(stamp, quality, false, true), "duplicate pointer sample");
                frames++;
            }
            if (quality == MotionQuality.Smooth)
            {
                pacer.Reset();
                for (int i = 0; i < rate; i++)
                {
                    var stamp = TimeSpan.FromSeconds((double)i/rate);
                    Require(pacer.Take(stamp, quality, true, false), "skipped smooth transition");
                }
            }
        }
        Console.WriteLine($"OK {frames} direct samples at 60/75/90/120/144/165/240 Hz, duplicate timestamps suppressed in all motion modes");
    }

    static void Paths()
    {
        int tracks = 0;
        Rect desktop = new(-3840,-1600,7680,3760);
        Size size = new(248,248);
        foreach (double rate in new double[]{ 60, 90, 120, 144, 165, 240 })
        foreach (double startScale in new double[]{ 1, 1.25, 1.5, 2 })
        foreach (Vector offset in new Vector[]{ new(), new(375.5,0), new(8.25,506.25), new(0,244.75) })
        {
            var grip = new Vector(67,111);
            var down = new Point(-1264,-215);
            Point Origin(Point p, double scale) => new(p.X / scale - grip.X, p.Y / scale - grip.Y);
            var move = new DragMotion(down,Origin(down,startScale),offset,size,desktop,startScale);
            Require(!move.Track(down + new Vector(1,1),startScale) && !move.Moving,"unintentional nudge");
            // A synthetic 1000 Hz pointer crosses the monitor boundary, reverses
            // twice and comes to rest. Each frame must use the newest sample.
            for (int i=1; i<=rate*2; i++)
            {
                double time=Math.Floor(i*1000/rate)/1000;
                var pointer = down + new Vector(Math.Round(2200*Math.Sin(time*3.9)),Math.Round(990*Math.Sin(time*5.1)));
                double scale = pointer.X >= 0 ? 1.75 : startScale;
                move.Track(pointer,scale);
                var expected = Origin(pointer,scale);
                Require((move.Position-expected).Length < .00001,"DPI or reversal drift");
                var window = new Point(Math.Round((expected.X-offset.X)*scale),Math.Round((expected.Y-offset.Y)*scale));
                Require(move.WindowPixels==window, "native inset drift");
                Require(!move.Track(pointer,scale),"stationary window moved twice");
                tracks++;
            }
            var last = new Point(170,351);
            move.Track(last,1);
            Require(!move.Release(new Rect(0,0,1920,1040),true,true) && move.Position==Origin(last,1), "lost last sample");
            Require(!move.Track(down,1), "move after release");
        }
        Console.WriteLine($"OK {tracks} sampled positions, 1000 Hz trajectories, rapid reversals, negative screens, DPI changes, four insets and exact release");
    }

    static void Drop()
    {
        Rect area = new(-1280,-40,1280,900);
        Size size = new(248,248);
        Point initial = new(-950,262);
        foreach (var x in new double[]{ -1279, -1262, -1261, -794, -267, -266, -249 })
        foreach (var y in new double[]{ -39, -22, -21, 450, 593, 594, 611 })
        foreach (bool snap in new[]{false,true})
        foreach (bool animate in new[]{false,true})
        {
            var m = new DragMotion(initial,initial,default,size,area,1);
            var at = new Point(x,y);
            m.Track(at,1);
            var end = DesktopGeometry.Place(area,size,at,snap);
            bool still = m.Release(area,snap,animate);
            Require(still == (animate && snap && end != at), "unexpected momentum");
            double distance = (at-end).Length;
            int frame=0;
            while (still)
            {
                still = m.Step(.005);
                double next = (m.Position-end).Length;
                Require(next < distance && ++frame <= 21, "edge bounce or long tail");
                distance=next;
            }
            Require(m.Position==end,"incorrect final edge");
        }
        var tap = new DragMotion(initial,initial,default,size,area,1);
        Require(!tap.Track(initial + new Vector(3, 3),1) && !tap.Moving && tap.Position == initial,
            "click jitter started a drag");
        var leading = new DragMotion(initial, initial, default, size, area, 1);
        long timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        Require(leading.InputDue(timestamp) && leading.Track(initial + new Vector(8, 0), 1), "pickup delayed");
        Require(!leading.InputDue(timestamp) && leading.InputDue(System.Diagnostics.Stopwatch.GetTimestamp() +
            System.Diagnostics.Stopwatch.Frequency / 50), "redundant input or missed fallback");
        leading.Release(area, false, false);
        Require(!leading.InputDue(long.MaxValue), "released motion still following input");
        var outside = new DragMotion(initial,initial,default,size,area,1);
        outside.Track(new Point(-99,648),1);
        Require(outside.Release(area,true,true) && !area.Contains(new Rect(outside.Position,size)), "overhang snapped");
        var previous=outside.Position;
        int steps=0;
        while (outside.Step(.01))
        {
            Require(++steps < 18 && outside.Position.X <= previous.X && outside.Position.Y <= previous.Y, "overhang flung");
            previous=outside.Position;
        }
        Require(area.Contains(new Rect(outside.Position,size)), "overhang still clipped");
        Console.WriteLine("OK 196 corner/edge releases, monotonic alignment within 105 ms, snap off and motion off");
    }

    static void Latency(Widget w)
    {
        w.SetLayout(PlayerLayout.HoverVinyl);
        var f = w.F;
        double slowest = 0, earliest = double.MaxValue, full = 0;
        int count = 0;
        foreach (var side in Enum.GetValues<VinylSide>())
        foreach (var hz in new double[] { 60, 90, 120, 144, 165, 240 })
        {
            var rect = side switch
            {
                VinylSide.Left => new Rect(-1026,-300,1300,770),
                VinylSide.Right => new Rect(-25,-300,1300,770),
                VinylSide.Up => new Rect(-400,-587,1080,850),
                _ => new Rect(-400,-30,1080,850)
            };
            f.Dock.Reset(f.Shelf);
            double first = 0, hit = 0, opened = 0;
            for (int i=1;i<=hz;i++)
            {
                double t = i/hz;
                f.Dock.Step(1/hz,true,false,false);
                if (f.Dock.Open && f.Dock.Info==null) f.Dock.Fit(rect, f.Shelf);
                if (!f.CardVisible) continue;
                Require(f.Card!.Value.Side == side,"latency check direction");
                if (first == 0 && f.Pose.Opacity > .05) first=t;
                var button = f.Part(1);
                if (hit == 0 && w.Hit(f.Card.Value.Place(button.Place(button.Pivot))) == 1) hit=t;
                if (f.Dock.Amount==1) { opened=t; break; }
            }
            Require(first is > 0 and <= .055 && hit > first && hit <= .19 && opened > hit && opened <= .29,
                $"slow response {side} {hz} {first} {hit} {opened}");
            slowest = Math.Max(hit,slowest);
            earliest = Math.Min(hit,earliest);
            full = Math.Max(full,opened);
            for (int i=0;i<Math.Ceiling(hz*.36);i++) f.Dock.Step(1/hz,false,false,false);
            Require(f.Dock.Amount == 0 && !f.Dock.Open, "did not settle after leave");
            count++;
        }
        f.Dock.Reset(f.Shelf);
        Console.WriteLine($"OK {count} directed timing samples, visible by 55 ms, play hit {earliest*1000:F1}-{slowest*1000:F1} ms, fully open by {full*1000:F1} ms");
    }

    // Mirror the order in which WPF input, render callbacks and button-up
    // can arrive. Never read the user's real pointer in this fixture.
    static void ClickRelease(Widget w)
    {
        int count = 0;
        w.S.LockPosition = false;
        foreach (bool desktop in new[]{true,false})
        foreach (var layout in Enum.GetValues<PlayerLayout>())
        foreach (bool snap in new[]{true,false})
        {
            w.S.Desktop = desktop;
            w.S.SnapEdges = snap;
            w.SetLayout(layout);
            w.Home();
            var at = w.PlayerOrigin;
            double scale = desktop ? DesktopLayer.Scale : VisualTreeHelper.GetDpi(w.F).DpiScaleX;
            Point At(double x, double y) => new((at.X+65+x)*scale,(at.Y+66+y)*scale);
            void Still(string name) => Require(!w.Dragging && !w.Frames.Direct &&
                (w.PlayerOrigin-at).Length < .001, name);
            foreach (bool card in new[]{false,true})
            foreach (bool second in new[]{false,true})
            foreach (int up in new[]{0,1,2})
            {
                int? action = second ? UiKey.Disc : null;
                w.BeginWindowDrag(At(0,0),card,action);
                w.ApplyDragSample(At(-3,3),true,true);
                w.ApplyDragSample(At(3,-3),true,true);
                // A render callback must never start motion by itself.
                w.ApplyDragSample(At(-90,54),true,false);
                Require((w.PlayerOrigin-at).Length < .001 && w.F.DragLift == 0,"click followed cursor");
                int? result = up == 0 ? w.ReleaseWindowDrag() : w.ApplyDragSample(At(-146,95),false,up == 1);
                Require(result == action && w.ReleaseWindowDrag() == null, "lost or repeated click");
                w.ApplyDragSample(At(-95,84),true,true);
                w.AdvanceWindowDrag(1d/60);
                Still("stale motion after mouse up");
                count++;
            }
            w.BeginWindowDrag(At(0,0));
            w.ApplyDragSample(At(-66,47),true,true);
            w.ApplyDragSample(At(-75,59),true,false);
            var end = at + new Vector(-75,59);
            Require((w.PlayerOrigin-end).Length < .001, "held movement dropped");
            w.ApplyDragSample(At(-230,190),false,false);
            w.ApplyDragSample(At(-320,266),true,true);
            Require(!w.Dragging && !w.Frames.Direct && (w.PlayerOrigin-end).Length < .001,
                "late release dragged player past last held point");
            w.BeginWindowDrag(At(-75,59));
            w.ApplyDragSample(null,false,false);
            Require(!w.Dragging && !w.Frames.Direct && (w.PlayerOrigin-end).Length < .001,
                "unreadable release position left capture active");
        }
        Console.WriteLine($"OK {count} rapid click/jitter samples, late and missing up, no post-release travel or repeated actions");
    }

    static void InterruptedDrag(Widget w)
    {
        w.S.Desktop = true;
        w.S.SnapEdges = w.S.LockPosition = false;
        w.S.Motion = MotionQuality.Smooth;
        w.S.Zoom = .72;
        w.SetLayout(PlayerLayout.HoverVinyl);
        w.Home();
        var f = w.F;
        var s = f.Shelf;
        var area = w.ToolsArea;
        double scale = DesktopLayer.Scale;
        Point Cursor(Point p) => new((p.X + 70) * scale, (p.Y + 70) * scale);
        void Step(int frames) { for (int i = 0; i < frames; i++) w.AdvancePanels(1d/120, true); }
        Step(60);
        w.OpenQueue(); Step(60);
        var side = s.Dock!.Value.Side;
        var header = s.Frame!.Value.Place(new Point(132 - ShelfLayout.Left, 32));
        Require(w.DragHandle(w.Hit(header), header), "queue title grip");
        var close = s.Frame.Value.Place(new Point(514 - ShelfLayout.Left, 34));
        Require(!w.DragHandle(w.Hit(close), close), "collapse should not drag");
        var at = w.PlayerOrigin;
        var target = at + new Vector(-10, 12);
        w.BeginWindowDrag(Cursor(at));
        w.TrackWindowDrag(Cursor(target));
        w.ReleaseWindowDrag();
        double minimum = s.Amount;
        double last = s.Dock!.Value.Box.Top;
        for (int i=0; i<75; i++)
        {
            Step(1);
            minimum = Math.Min(minimum, s.Amount);
            if (s.Dock is { } panel)
            {
                Require(Math.Abs(panel.Box.Top - last) < 2.5, "same side layout jumped");
                last = panel.Box.Top;
            }
        }
        bool aligned = s.Dock?.Side == side && minimum == 1;
        w.ToggleLibrary(); Step(65);
        w.BeginWindowDrag(Cursor(w.PlayerOrigin));
        w.TrackWindowDrag(Cursor(new Point(area.Right - 115, area.Top + 56)));
        w.CancelPress();
        bool inside = Rect.Inflate(area, .01, .01).Contains(new Rect(w.PlayerOrigin, w.PlayerSize));
        Console.WriteLine($"same-side nudge visibility={minimum:F2} sameSide={aligned} capture loss inside={inside}");
        Require(aligned && inside, "small drag blink or stranded player");
        Step(80);
        // The pointer is 18 DIPs inside the display even when the disc center
        // is just over the boundary to an adjacent display.
        w.BeginWindowDrag(Cursor(w.PlayerOrigin));
        w.TrackWindowDrag(Cursor(new Point(area.Right - 88, area.Top + 100)));
        w.ReleaseWindowDrag();
        Require(Rect.Inflate(area, .01, .01).Contains(new Rect(w.PlayerOrigin, w.PlayerSize)), "released to wrong monitor");
        Step(80);
        var card = f.Card!.Value;
        var title = card.Place(new Point(93, 34));
        Require(w.DragHandle(w.Hit(title), title), "nonfunctional title grip");
        foreach (int key in new[] {UiKey.Seek, UiKey.Speaker, UiKey.Queue, UiKey.Library, UiKey.Play})
        {
            var point = card.Place(f.Target(key).Center);
            Require(!w.DragHandle(w.Hit(point), point), "stole a button");
        }
        at = w.PlayerOrigin;
        w.BeginWindowDrag(Cursor(at), holdCard: true);
        w.TrackWindowDrag(Cursor(at + new Vector(-29, 18)));
        Step(35);
        Require(f.CardAmount == 1 && f.CardVisible, "title disappeared beneath grip");
        w.ReleaseWindowDrag();
        Step(40);
        at = w.PlayerOrigin;
        w.BeginWindowDrag(Cursor(at), doubleClick: UiKey.Disc);
        w.TrackWindowDrag(Cursor(at + new Vector(-19, 10)));
        Require(w.ReleaseWindowDrag() == null, "second drag opened a dialog");
        w.BeginWindowDrag(Cursor(w.PlayerOrigin), doubleClick: UiKey.Disc);
        Require(w.ReleaseWindowDrag() == UiKey.Disc, "stationary double click lost");
        Console.WriteLine("OK title grip, queue header, button priority, drag after tap and stationary double click");
        w.Home();
    }

    static void Integration(Widget w)
    {
        int cases=0;
        var f=w.F;
        w.S.AutoConnect=false;
        w.S.SnapEdges=false;
        foreach (var desktop in new[]{ true, false })
        foreach (var quality in Enum.GetValues<MotionQuality>())
        foreach (var layout in Enum.GetValues<PlayerLayout>())
        {
            w.S.Motion=quality;
            w.S.Desktop=desktop;
            w.SetLayout(layout);
            w.Home();
            for (int i=0;i<30;i++) w.AdvancePanels(1d/60,true);
            var at=w.PlayerOrigin;
            double scale = desktop ? DesktopLayer.Scale : VisualTreeHelper.GetDpi(f).DpiScaleX;
            Point Pointer(Point origin) => new((origin.X+40)*scale,(origin.Y+35)*scale);
            w.S.LockPosition=true;
            w.BeginWindowDrag(Pointer(at));
            Require(!w.Dragging,"locked drag");
            w.S.LockPosition=false;
            w.BeginWindowDrag(Pointer(at));
            w.ReleaseWindowDrag();
            Require((w.PlayerOrigin-at).Length<.01 && !w.Dragging,"simple tap moved widget");
            w.BeginWindowDrag(Pointer(at));
            var box = new Rect(w.Left,w.Top,w.Width,w.Height);
            var aim=at+new Vector(-52,37);
            for (int i=1;i<=20;i++)
            {
                var point = at + (aim-at) * (i/20d);
                w.TrackWindowDrag(Pointer(point));
                w.AdvanceWindowDrag(.01);
                w.AdvancePanels(.01,true);
                var expected = i == 1 ? at : point; // first sample is inside the click rectangle
                Require((w.PlayerOrigin-expected).Length<.001,"widget lags the grip");
                Require(box==new Rect(w.Left,w.Top,w.Width,w.Height),"native bounds changed while held");
            }
            Require(w.Frames.Direct && w.Dragging && f.DragLift==(quality==MotionQuality.Off?0:1),"pickup feedback");
            if (f.VinylMode) Require(f.Dock.Amount==0 && !f.Dock.Open, "song card did not fold in transit");
            w.ReleaseWindowDrag();
            Require(!w.Frames.Direct && !w.Dragging && (w.PlayerOrigin-aim).Length<.01,"release did not commit");
            for (int i=0;i<20;i++) w.AdvancePanels(.01,false);
            Require(f.DragLift==0 && f.Dock.Info==null, "shadow or bounds did not settle");
            w.BeginWindowDrag(Pointer(aim));
            w.TrackWindowDrag(Pointer(at));
            w.CancelPress();
            Require(!w.Dragging && !w.Frames.Direct && (w.PlayerOrigin-at).Length<.01,"capture loss jumped or leaked");
            cases++;
        }
        w.S.Desktop=true; w.S.SnapEdges=true; w.S.Motion=MotionQuality.Smooth;
        w.SetLayout(PlayerLayout.HoverVinyl);
        w.Home();
        var origin=w.PlayerOrigin;
        double zoom=DesktopLayer.Scale;
        Point Cursor(Point point) => new((point.X+80)*zoom,(point.Y+75)*zoom);
        w.BeginWindowDrag(Cursor(origin));
        w.TrackWindowDrag(Cursor(origin+new Vector(10,0)));
        w.ReleaseWindowDrag();
        Require(w.Dragging,"alignment did not start");
        w.AdvanceWindowDrag(.024);
        var mid=w.PlayerOrigin;
        Require(mid.X>origin.X+10 && mid.X<origin.X+22, "alignment speed");
        w.CancelPress();
        w.BeginWindowDrag(Cursor(mid));
        w.TrackWindowDrag(Cursor(origin));
        w.ReleaseWindowDrag();
        Require(!w.Dragging && (origin-w.PlayerOrigin).Length<.01,"regrab kept stale edge target");
        w.OpenQueue();
        for (int i=0;i<40;i++) w.AdvancePanels(.01,false);
        w.BeginWindowDrag(Cursor(origin));
        var target=origin+new Vector(-70,55);
        w.TrackWindowDrag(Cursor(target));
        w.AdvancePanels(.15,false);
        w.ReleaseWindowDrag();
        Require(f.Shelf.Open && f.Shelf.Dock!=null && (target-w.PlayerOrigin).Length<.01,"manual queue or anchor lost");
        w.ToggleLibrary();
        for (int i=0;i<65;i++) w.AdvancePanels(.01,false);
        Require(!w.Frames.Running && !w.Frames.Direct && !w.Dragging && !w.IsVisible &&
            new WindowInteropHelper(w).Handle==IntPtr.Zero && w.DesktopHandle==IntPtr.Zero,"not detached");
        Console.WriteLine($"OK {cases} detached widget cases, lock, capture loss, re-grab during alignment and open queue retained, no input injection");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PixelRect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle, out PixelRect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);

    // These private surfaces never have WS_VISIBLE. Exercise the native move
    // flags and both coordinate spaces without touching Explorer or input.
    static void HiddenSurfaces()
    {
        static HwndSource Surface(IntPtr parent)
        {
            var source = new HwndSource(new HwndSourceParameters("Sonny wave private positioning test",198,199)
            {
                ParentWindow = parent,
                WindowStyle = parent == 0 ? unchecked((int)0x80000000) : 0x40000000,
                ExtendedWindowStyle = 0x08000080,
                PositionX = 137, PositionY = 81,
                UsesPerPixelTransparency = true
            });
            source.SizeToContent = SizeToContent.Manual;
            return source;
        }
        using var container=Surface(0);
        using var child=Surface(container.Handle);
        using var floating=Surface(0);
        foreach (var (surface, parent) in new[] { (child,container.Handle), (floating,IntPtr.Zero) })
        {
            var window=surface.Handle;
            Require(!IsWindowVisible(window) && !IsWindowVisible(container.Handle),"unexpected visible fixture");
            Require(GetWindowRect(window,out var initial),"fixture geometry");
            for (int i=0; i<240; i++)
            {
                var at = new Point(271+Math.Round(84*Math.Sin(i*.07)),213+Math.Round(79*Math.Cos(i*.11)));
                Require(DesktopLayer.MoveSurface(window,parent,at),"native move rejected");
                Require(GetWindowRect(window,out var actual) && actual.Left==at.X && actual.Top==at.Y
                    && actual.Right-actual.Left==initial.Right-initial.Left && actual.Bottom-actual.Top==initial.Bottom-initial.Top
                    && !IsWindowVisible(window), "native move resized, exposed or shifted private surface");
            }
        }
        Console.WriteLine("OK 480 exact Win32 moves on private hidden child and floating surfaces, stable size and no activation requested");
    }

    static void QuickExit()
    {
        string root=Path.GetFullPath(Path.Combine(".check","vinyl-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var w=new Widget(true,root);
        Point target;
        try
        {
            w.S.AutoConnect=false;
            w.SetLayout(PlayerLayout.HoverVinyl);
            w.Home();
            var at=w.PlayerOrigin;
            double scale=DesktopLayer.Scale;
            target=at+new Vector(-123,81);
            w.Save();
            var before=File.ReadAllBytes(Path.Combine(root,"settings.json"));
            w.BeginWindowDrag(new Point((at.X+44)*scale,(at.Y+77)*scale));
            w.TrackWindowDrag(new Point((target.X+44)*scale,(target.Y+77)*scale));
            w.ReleaseWindowDrag();
            Require((w.PlayerOrigin-target).Length<.01 &&
                before.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root,"settings.json"))),
                "unexpected synchronous drag write");
        }
        finally { w.Close(); }
        var again=new Widget(true,root);
        try { Require((again.PlayerOrigin-target).Length<.01, "location lost on immediate close"); }
        finally { again.Close(); }
        Console.WriteLine("OK drag writes deferred, restart immediately after release restores the exact position");
    }

    static void RenderSamples(Widget w)
    {
        var f = w.F;
        var size = new Size(248,248);
        f.Dock.Reset(f.Shelf);
        f.Layout=PlayerLayout.HoverVinyl;
        f.Motion.Static(false,false,true,.35);
        f.Motion.Speed=200;
        f.Measure(size); f.Arrange(new Rect(size));
        f.Heat[4]=1;
        const int count=600;
        var times = new double[count];
        long allocated=0;
        for (int i=-60;i<count;i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long tick = System.Diagnostics.Stopwatch.GetTimestamp();
            f.Motion.Step(1d/120,false,false,true,null,.35);
            f.AdvanceLift(1d/120,true,false);
            f.InvalidateVisual();
            f.UpdateLayout();
            if (i < 0) continue;
            times[i] = System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Require(VisualTreeHelper.GetDrawing(f) is { Bounds.IsEmpty: false } && f.DragLift == 1 && !w.IsVisible,
            "no retained drawing");
        Array.Sort(times);
        Console.WriteLine($"OK {count} offscreen drag drawing updates, {allocated/count} bytes per frame, CPU p50={times[count/2]:F4} ms, p95={times[count*95/100]:F4} ms (excludes compositor)");
    }

    internal static void WhilePlaying(Widget w)
    {
        var at=w.PlayerOrigin;
        var f=w.F;
        double scale=w.S.Desktop ? DesktopLayer.Scale : VisualTreeHelper.GetDpi(f).DpiScaleX;
        Point Pointer(Point point) => new((point.X+72)*scale,(point.Y+83)*scale);
        bool snap=w.S.SnapEdges;
        w.S.SnapEdges=false;
        try
        {
            w.BeginWindowDrag(Pointer(at));
            for (int i=1;i<=24;i++)
            {
                double t=i*Math.PI/24;
                var next=at+new Vector(-62*Math.Sin(t),35*Math.Sin(t*2));
                w.TrackWindowDrag(Pointer(next));
                w.AdvanceWindowDrag(1d/120);
                w.AdvancePanels(1d/120,true);
                var size=new Size(w.Width,w.Height);
                f.Measure(size); f.Arrange(new Rect(size)); f.InvalidateVisual(); f.UpdateLayout();
                Require((w.PlayerOrigin-next).Length<.01 && w.P.Muted && w.P.Playing && w.P.Volume==0,
                    "muted playback interrupted during drag");
            }
            w.ReleaseWindowDrag();
            Require(!w.Dragging && !w.Frames.Direct && f.Dock.Info==null && (w.PlayerOrigin-at).Length<.01,
                "drag left stale bounds or position");
        }
        finally { w.S.SnapEdges=snap; }
    }

    internal static Task Run(Widget w)
    {
        Cadence();
        Paths();
        Drop();
        Latency(w);
        Integration(w);
        ClickRelease(w);
        InterruptedDrag(w);
        RenderSamples(w);
        HiddenSurfaces();
        QuickExit();
        return Task.CompletedTask;
    }
}
