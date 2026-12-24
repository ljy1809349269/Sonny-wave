using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

// Feed physical positions through the production hover sampler, then check
// what can be seen and clicked on that frame. No real pointer or HWND.
internal static class HoverResponseChecks
{
    static readonly Point disc = new(124, 124);
    static readonly Point away = new(-80, -80);
    static readonly Rect[] areas = [new(-25,-300,1300,770),new(-1026,-300,1300,770),
        new(-400,-30,1080,850),new(-400,-587,1080,850)];
    static readonly int[] buttons = [UiKey.Previous, UiKey.Play, UiKey.Next, UiKey.Queue,
        UiKey.Speaker, UiKey.Library, UiKey.Seek];
    static void Require(bool pass, string name)
    {
        if (!pass) throw new InvalidOperationException(name);
    }

    internal static void Tick(Widget w, Point point, double dt)
    {
        var f = w.F;
        bool routed = f.ContainsDesignSurface(point);
        w.AdvancePanels(dt, f.VinylHoverAt(point, default, 1, 1, routed));
    }

    static void Measure(Widget w, Rect area, int hz)
    {
        var f = w.F;
        var d = f.Dock;
        d.Reset(f.Shelf);
        d.Fit(area, f.Shelf);
        var target = d.CardSlot!.Value;
        double dt = 1d / hz;
        int cue = 0, title = 0, play = 0, all = 0, opened = 0, fade = 0, closed = 0;
        bool Clickable(int id) => w.Hit(target.Place(f.Target(id).Center)) == id;
        for (int i = 1; i <= hz; i++)
        {
            Tick(w, disc, dt);
            if (!f.CardVisible) continue;
            if (cue == 0 && f.Pose.Opacity >= .10) cue = i;
            if (title == 0 && f.Part(UiKey.Outside).Opacity >= .80) title = i;
            if (play == 0 && Clickable(UiKey.Play)) play = i;
            if (all == 0 && Array.TrueForAll(buttons, Clickable)) all = i;
            if (d.Amount == 1) { opened = i; break; }
        }
        for (int i = 1; i <= hz; i++)
        {
            Tick(w, away, dt);
            if (i == 1) Require(!d.Open && d.Amount < 1, "clean exit still waiting");
            if (fade == 0 && f.Part(UiKey.Play).Opacity < .95) fade = i;
            if (d.Amount == 0) { closed = i; break; }
        }
        int Ms(int frames) => (int)Math.Round(1000d * frames / hz);
        Console.WriteLine($"{target.Side} {hz} Hz [ms] cue={Ms(cue)} text80={Ms(title)} play={Ms(play)} " +
            $"all={Ms(all)} full={Ms(opened)} playFade={Ms(fade)} gone={Ms(closed)}");
        // One refresh of quantization is allowed at every sample rate.
        bool By(int frames, double seconds) => frames > 0 && frames * dt <= seconds + dt;
        Require(By(cue,.029) && By(title,.136) && By(play,.112) && By(all,.147)
            && By(opened,.195) && By(fade,.079) && By(closed,.179),"hover response exceeded budget");
    }

    static void Crossing(Widget w, Rect area, int hz)
    {
        var f = w.F;
        var d = f.Dock;
        double dt = 1d / hz;
        d.Reset(f.Shelf);
        d.Fit(area,f.Shelf);
        var slot = d.CardSlot!.Value;
        var v = new CardPose(slot,1).Direction;
        var gap = disc + v * 114;
        var diagonal = disc + v * 92 + new Vector(-v.Y,v.X) * 72;
        var play = slot.Place(f.Target(UiKey.Play).Center);
        void Hold(Point p, double seconds)
        {
            for (int i = 0; i < (int)Math.Round(seconds * hz); i++) Tick(w,p,dt);
        }
        Hold(gap,.20); Hold(play,.20);
        Require(d.Amount == 0, "an invisible target opened the card");
        Hold(disc,.05);
        Hold(gap,.04);
        Hold(play,.30);
        Require(d.Amount == 1 && w.Hit(play) == UiKey.Play, "outran the opening edge");
        foreach (var p in new[] {gap,diagonal})
        {
            Hold(p,.15);
            Require(d.Amount == 1 && w.Hit(p) == UiKey.Outside, "crossing closed or captured a click");
            Hold(play,.1);
            Hold(p,.06);
            Tick(w,away,dt);
            Require(!d.Open && d.Amount < 1, "departing the crossing kept a stale timer");
            Hold(disc,.3);
        }
        Hold(gap,.5);
        Require(d.Amount == 0 && !d.Open, "stationary gap retained the card");
        // The rim and the far edge can straddle a physical pixel on a scaled
        // display. A brief miss should not retract or enlarge either click area.
        var center = slot.Place(new Point(174,104));
        double half = v.X == 0 ? slot.Box.Height / 2 : slot.Box.Width / 2;
        foreach (var (edge,outward) in new[] {(disc-v*108,-v),(center+v*half,v)})
        {
            Hold(disc,.25);
            for (int i=0;i<8;i++)
            {
                Tick(w,edge+outward,dt);
                Require(d.Open && d.Amount == 1 && w.Hit(edge+outward) == UiKey.Outside,
                    "single-pixel jitter withdrew the card or blocked the desktop");
                Tick(w,edge-outward,dt);
            }
            Hold(edge+outward,.3);
            Require(!d.Open && d.Amount == 0, "sustained edge departure stayed open");
        }
    }

    static void Reversal(Widget w, Rect area)
    {
        var f = w.F;
        var d = f.Dock;
        d.Reset(f.Shelf);
        d.Fit(area,f.Shelf);
        for (int i = 0; i < 80; i++) Tick(w,disc,.001);
        double before = d.Amount;
        for (int i = 1; i <= 46; i++)
        {
            Tick(w,away,.001);
            Require(d.Amount - before <= .021 && (i < 20 || d.Amount < before), "overshot departure");
        }
        before = d.Amount;
        Require(before is > .1 and < .25, "reversal fixture missed the moving glass");
        for (int i = 1; i <= 220; i++)
        {
            Tick(w,disc,.001);
            Require(before - d.Amount <= .022 && (i < 20 || d.Amount > before), "re-entry stalled");
        }
        Require(d.Amount == 1 && d.Open, "reversal never settled");
    }

    // Vary the first frame offset over one full refresh, in both directions.
    // A single sample rate can otherwise hide a jump near the end of a mask.
    static void Continuity(Widget w, Rect area)
    {
        var f = w.F;
        var d = f.Dock;
        int[] parts = [..buttons, UiKey.Gain, UiKey.Outside];
        double maxFade = 0, maxEdge = 0;
        int part = -1;
        for (int delay=0;delay<17;delay++)
        {
            d.Reset(f.Shelf);
            d.Fit(area,f.Shelf);
            var target = d.CardSlot!.Value;
            var opacity = new double[parts.Length];
            Rect last = Rect.Empty;
            for (int i=0;i<34;i++)
            {
                Tick(w,i<17 ? disc : away, i is 0 or 17 ? (delay+.5)/1000 : 1d/60);
                var pose = new CardPose(target.At(CardPose.Growth(d.Amount)),d.Amount);
                var box = pose.Aperture;
                var frame = new Rect(pose.Panel.Place(box.TopLeft),pose.Panel.Place(box.BottomRight));
                if (!last.IsEmpty)
                {
                    maxEdge = Math.Max(maxEdge,Math.Max(Math.Abs(last.Left-frame.Left),Math.Abs(last.Right-frame.Right)));
                    maxEdge = Math.Max(maxEdge,Math.Max(Math.Abs(last.Top-frame.Top),Math.Abs(last.Bottom-frame.Bottom)));
                }
                last = frame;
                for (int j=0;j<parts.Length;j++)
                {
                    var item = f.Part(parts[j]);
                    double change = Math.Abs(item.Opacity-opacity[j]);
                    if (change > maxFade) { maxFade = change; part = parts[j]; }
                    opacity[j] = item.Opacity;
                }
            }
        }
        Console.WriteLine($"{d.CardSlot!.Value.Side} peak 60Hz edge={maxEdge:F1}, fade={maxFade:F3} (part {part})");
        Require(maxEdge <= 65 && maxFade < .56, "abrupt edge or control fade");
    }

    static void Labels(Widget w)
    {
        var f = w.F;
        f.Dock.Reset(f.Shelf);
        f.Dock.Fit(areas[0],f.Shelf);
        Tick(w,disc,.3);
        var size = f.Dock.Bounds.Size;
        f.Measure(size); f.Arrange(new Rect(size));
        var box = f.Dock.Info!.Value.Box;
        var crop = new Int32Rect((int)box.X+16,(int)box.Y+12,213,73);
        int[] Paint(string title,string artist,bool dark = false)
        {
            Require(w.P.RestoreQueue([new Song(title,artist,"","",File:"fixture.wav")],0,0),"local metadata");
            f.Player.Update(w.P);
            f.Dark=dark;
            f.Motion.Static(false,dark,false,0);
            f.NoticeLife=f.VolumeLife=0;
            f.InvalidateVisual(); f.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(f);
            var pixels = new int[crop.Width*crop.Height];
            bitmap.CopyPixels(crop,pixels,crop.Width*4,0);
            return pixels;
        }
        var original=Paint("Sea Glass","Sonny wave");
        Require(original.AsSpan().SequenceEqual(Paint("Sea Glass","Sonny wave")), "repeated text changed");
        Require(!original.AsSpan().SequenceEqual(Paint("Nightfall","Sonny wave")), "stale title");
        Require(!original.AsSpan().SequenceEqual(Paint("Sea Glass","New artist")), "stale byline");
        string longTitle = "越过海岸边的灯塔 · The long road home";
        var longLight = Paint(longTitle,"Sonny wave");
        Require(!longLight.AsSpan().SequenceEqual(original), "stale long title");
        var dark = Paint(longTitle,"Sonny wave",true);
        Require(!dark.AsSpan().SequenceEqual(longLight) && longLight.AsSpan().SequenceEqual(Paint(longTitle,"Sonny wave")),
            "theme round trip changed glyphs");
        Require(original.AsSpan().SequenceEqual(Paint("Sea Glass","Sonny wave")), "metadata round trip changed glyphs");
        Require(!w.IsVisible && !w.P.Playing && !w.Frames.Running, "hover tests lost isolation");
        Console.WriteLine("OK vector lettering refresh on title, byline, overflow and both themes");
    }

    static void DrawingCost(Widget w)
    {
        var f = w.F;
        f.Dock.Reset(f.Shelf);
        f.Dock.Fit(areas[0],f.Shelf);
        var size = f.Dock.Bounds.Size;
        f.Measure(size); f.Arrange(new Rect(size));
        var elapsed = new double[1200];
        long allocated = 0;
        for(int i = -120; i < elapsed.Length; i++)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread(), tick = Stopwatch.GetTimestamp();
            Tick(w, (i+120)%60 < 30 ? disc : away, 1d/120);
            f.InvalidateVisual(); f.UpdateLayout();
            if (i < 0) continue;
            elapsed[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
            allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
        }
        Array.Sort(elapsed);
        Console.WriteLine($"Hover UI thread, no compositor: {elapsed.Length} frames, {allocated/elapsed.Length} bytes/frame, " +
            $"p50={elapsed[600]:F4} ms p95={elapsed[1140]:F4} ms");
    }

    static void Feedback(Face f)
    {
        int samples = 0;
        foreach (int hz in new[] {30,60,90,120,144,165,240})
        for (int key=0; key<f.Heat.Length; key++)
        {
            double dt = 1d/hz;
            f.Hover = key;
            int bright = 0;
            for (int i=1; i<=Math.Ceiling(.17*hz); i++)
            {
                double before = f.Heat[key];
                f.AdvanceFeedback(dt,false);
                Require(f.Heat[key] >= before && f.Heat[key] <= 1,"highlight overshot");
                if (bright==0 && f.Heat[key] >= .9) bright = i;
            }
            Require(bright>0 && bright*dt<=.08+dt && f.Heat[key]==1,"late button feedback");
            f.Hover = UiKey.Outside;
            f.AdvanceFeedback(.035,false);
            f.Hover = key;
            double turning = f.Heat[key];
            f.AdvanceFeedback(.001,false);
            Require(f.Heat[key] < turning && turning-f.Heat[key]<.02,"feedback velocity reset on reversal");
            f.AdvanceFeedback(.04,false);
            Require(f.Heat[key] > turning,"feedback did not reverse");
            f.Hover=UiKey.Outside;
            Require(!f.AdvanceFeedback(.2,false) && f.Heat[key]==0,"idle feedback kept ticking");
            f.Hover=key;
            Require(!f.AdvanceFeedback(.001,true) && f.Heat[key]==1,"disabled feedback still animating");
            f.Hover=UiKey.Outside;
            f.AdvanceFeedback(.001,true);
            samples++;
        }
        Console.WriteLine($"OK {samples} pointer highlights, smooth reversal, idle settle and effects off");
    }

    internal static Task Run(Widget w)
    {
        Feedback(w.F);
        w.SetLayout(PlayerLayout.HoverVinyl);
        foreach (var area in areas)
        {
            foreach (int hz in new[] { 30, 60, 90, 120, 144, 165, 240 })
            {
                Measure(w, area, hz);
                Crossing(w,area,hz);
            }
            Reversal(w,area);
            Continuity(w,area);
        }
        DrawingCost(w);
        Labels(w);
        w.F.Dock.Reset(w.F.Shelf);
        return Task.CompletedTask;
    }
}
