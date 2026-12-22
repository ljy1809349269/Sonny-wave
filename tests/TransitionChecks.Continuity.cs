using System;
using System.Windows;
using SonnyWave;

internal static partial class TransitionChecks
{
    static readonly int[] rates = [30, 60, 90, 120, 144, 165, 240];

    static void LongTitles()
    {
        int jumps = 0, frames = 0;
        double largest = 0;
        foreach (int rate in rates)
        {
            double dt = 1d / rate;
            var title = new TitleScroll();
            var motion = new Motion();
            double span = 304;
            for (int i = 0; i < rate * 300; i++) title.Step(dt, span);
            double previous = title.Offset(span);
            for (int i = 0; i < rate * 8; i++)
            {
                motion.Step(dt, (i * 5 / rate % 7) < 4, false, false, null);
                double next = 520 - (216 - 41 * motion.Mode);
                title.Step(dt, next);
                double now = title.Offset(next);
                double delta = Math.Abs(now - previous);
                largest = Math.Max(largest, delta);
                if (delta > Math.Abs(next - span) + 51 * dt + .0001) jumps++;
                Require(now >= 0 && now <= next, "title escaped its clip");
                previous = now; span = next; frames++;
            }
            title.Reset();
            Require(title.Offset(span) == 0, "new title should start at the beginning");
        }
        Check(jumps == 0, $"long title after five minutes: {frames} frames, {jumps} jumps, max step {largest:F2} px");
    }

    static void CompactTransitions(Widget w)
    {
        Home(w);
        w.SetLayout(PlayerLayout.Full);
        var f = w.F; var s = f.Shelf;
        s.FitForPlayer(84, 136, 1, f.DesignWidth, f.DesignHeight);
        Require(s.Dock != null, "requires compact overlap");
        int clashes = 0, ghosts = 0;
        foreach (bool opening in new[] { true, false })
        {
            s.Open = opening;
            for (int i = 1; i <= 99; i++)
            {
                s.Amount = i / 100d;
                if (f.PlayerLayerOpacity > .01 && f.ListInkOpacity > .01) clashes++;
                var close = s.Frame!.Value.Place(new(514 - ShelfLayout.Left, 34));
                if ((!opening || f.ListInkOpacity < .30) && w.Hit(close) == UiKey.Collapse) ghosts++;
            }
        }
        Check(clashes == 0 && ghosts == 0, $"compact player/list change: {clashes} double texts, {ghosts} early or late close hits");
        s.Open = false; s.Settle();
        w.SetLayout(PlayerLayout.HoverVinyl);
    }
    static void HandoffCadence(Widget w)
    {
        int[] commands = [UiKey.Play, UiKey.Previous, UiKey.Next, UiKey.Queue, UiKey.Library, UiKey.Seek, UiKey.Speaker, UiKey.Gain];
        int overlap = 0, blocked = 0, total = 0, listHits = 0, cardHits = 0, cases = 0;
        var f = w.F; var s = f.Shelf;
        foreach (int rate in rates)
            foreach (var side in Enum.GetValues<VinylSide>())
                foreach (double zoom in new[] { .64, 1, 1.45 })
                {
                    Home(w);
                    double dt = 1d / rate;
                    Step(w, true, rate / 2, dt);
                    double width = 1920 / zoom, height = 1040 / zoom;
                    f.VolumeLife = 2;
                    var area = new Rect(side switch
                    {
                        VinylSide.Left => 280 - width,
                        VinylSide.Right => -30,
                        _ => 124 - width / 2
                    }, side switch
                    {
                        VinylSide.Up => 266 - height,
                        VinylSide.Down => -30,
                        _ => 124 - height / 2
                    }, width, height);
                    w.OpenQueue();
                    f.Dock.Fit(area, s, zoom);
                    Require(f.Dock.Info?.Side == side, "direction fit " + side + " " + zoom);
                    for (int i = 0; i < rate; i++)
                    {
                        if (i == rate / 2) w.ToggleLibrary();
                        if (i == rate / 2 + 1) w.OpenQueue();
                        if (i == rate * 6 / 10) w.ToggleLibrary();
                        Step(w, true, 1, dt);
                        if (f.SongLayerOpacity > 0 && f.ListInkOpacity > 0) overlap++;
                        if (f.ListInteractive && s.Frame is { } panel)
                        {
                            var close = panel.Place(new(514 - ShelfLayout.Left, 34));
                            if (w.Hit(close) != UiKey.Collapse) blocked++;
                            listHits++;
                        }
                        if (!s.Open && f.SongLayerOpacity > .8 && f.Card is { } card && f.CardAmount == 1)
                        {
                            foreach (int key in commands)
                            {
                                if (key == UiKey.Gain && f.VolumeLevel == null) continue;
                                if (w.Hit(card.Place(f.Target(key).Center)) != key) blocked++;
                                cardHits++;
                            }
                        }
                        total++;
                    }
                    Require(!s.Open && s.Amount == 0 && f.CardVisible && f.CardAmount == 1, "didn't settle");
                    cases++;
                }
        Check(overlap == 0 && blocked == 0 && cardHits > 0 && listHits > 0,
            $"{cases} mid-close reversals, {total} frames: {overlap} double texts, {blocked}/{cardHits + listHits} blocked controls");
    }

    static void Cadence(Widget w)
    {
        using var scheduler = new FrameScheduler(_ => true);
        int steps = 0;
        foreach (var quality in Enum.GetValues<MotionQuality>())
        {
            scheduler.Quality(quality); scheduler.Wake();
            Require(scheduler.FollowingDisplay, "first render delayed " + quality);
            scheduler.Stop();
            w.S.Motion = w.F.Quality = quality;
            Home(w);
            Step(w, true, 20, 1d / 30);
            w.OpenQueue();
            Step(w, true, 1);
            if (quality == MotionQuality.Off) Require(w.F.Shelf.Amount == 1, "off didn't open immediately");
            Step(w, true); w.ToggleLibrary(); Step(w, false, 1);
            if (quality == MotionQuality.Off) Require(w.F.Shelf.Amount == 0, "off didn't close immediately");
            Step(w, false);
            Require(!w.Frames.Transition, "scheduler didn't rest " + quality);
            steps++;
        }
        w.S.Motion = w.F.Quality = MotionQuality.Smooth;
        foreach (int rate in rates)
        {
            var motion = w.F.Motion;
            double dt = 1d / rate;
            motion.Static(false, false, false, 0);
            for (int i = 0; i < rate * 4; i++)
            {
                if (i == 0 || i == rate / 5 || i == rate) motion.ChangeRecord();
                double angle = motion.Angle;
                motion.Step(dt, i >= rate / 3 && i < rate * 2 / 3, i >= rate, i < rate * 2, null, .30);
                Step(w, false, 1, dt);
                double delta = motion.Angle - angle;
                if (delta < 0) delta += 360;
                Require(delta <= 200 * dt + .0001, $"motor teleported {delta} at {rate} Hz frame {i} from {angle} to {motion.Angle}");
                Require(!motion.Transitioning || w.Frames.Transition, "lost swap cadence");
                steps++;
            }
            Require(!w.Frames.Transition, "persistent high rate");
        }
        Check(true, $"{steps} cadence and playback checks including disabled animations, repeated skips and material reversal");
    }
}
