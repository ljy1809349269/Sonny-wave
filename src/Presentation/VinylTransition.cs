namespace SonnyWave;

internal sealed partial class Face
{
    // During the exchange only one set of text and controls may be visible.
    // The outer glass is continuous when both panels open to the same side.
    const double Handoff = .39, FrameSettled = .62;
    double PanelFade => Dock.WithdrawalStart > 0 ? Motion.Smooth(Shelf.Amount / Min(Handoff, Dock.WithdrawalStart)) : 1;
    internal double SongLayerOpacity => 1 - CardPose.Segment(Max(Shelf.Amount, Dock.WithdrawalStart), .01, Handoff);
    double InkFade => !VinylMode && Shelf.Dock != null ? CardPose.Segment(Shelf.Amount, .50, .85) : 1;
    internal double ListInkOpacity => ListLayerOpacity * InkFade;
    internal double ListLayerOpacity => Shelf.Dock == null ? Min(1, Shelf.Amount * 1.65) :
        !VinylMode || Dock.Amount == 0 ? Motion.Smooth(Shelf.Amount) :
        CardPose.Segment(Shelf.Amount, Handoff, .90);

    internal VinylHover VinylHoverAt(Point cursorPixels, Point origin, double dpi, double zoom, bool routed)
    {
        var p = new Point((cursorPixels.X / dpi - origin.X) / zoom, (cursorPixels.Y / dpi - origin.Y) / zoom);
        bool resting = OverRestingTarget(p);
        VinylHover miss = default;
        if (!resting && Dock.Open && Dock.Info is { } card)
        {
            // A straight or diagonal route to the fitted card may leave the
            // circular rim well before the 12-unit gap. Include the near
            // corners of the glass, but not the other edges of the widget.
            var box = card.Box;
            var pose = new CardPose(card, 1);
            var v = pose.Direction;
            var center = new Point(X,Y);
            double along = (p - center) * v;
            var near = v.X < 0 || v.Y < 0 ? box.BottomRight : box.TopLeft;
            double edge = (near - center) * v;
            double corner = pose.Surface.Radius * card.Scale;
            bool across = v.X != 0 ? p.Y >= box.Top && p.Y <= box.Bottom : p.X >= box.Left && p.X <= box.Right;
            if (across && along >= R * .45 && along <= edge + corner)
                miss = VinylHover.Crossing;
            else
            {
                // Allow one low-refresh miss within two physical pixels of
                // either resting outline. Never enlarge the OS hit region.
                double pad = 2 / (dpi * zoom);
                var fringe = new HitRegion(UiKey.Surface,Rect.Inflate(box,pad,pad),corner+pad);
                if ((p-center).Length <= R+pad || fringe.Contains(p)) miss = VinylHover.Edge;
            }
        }
        return Dock.HoverAt(cursorPixels, routed, resting, miss);
    }

    internal bool OverRestingTarget(Point p)
    {
        if (Target(UiKey.Disc).Contains(p)) return true;
        return Dock.Info is { } info && new CardPose(info, 1).Surface.Contains(info.Map(p));
    }

    internal HitRegion? SharedGlass
    {
        get
        {
            if (!VinylMode || Shelf.Amount is <= 0 or >= 1 || Dock.Amount < .20 ||
                Shelf.Frame is not { } list || Card is not { } song || list.Side != song.Side) return null;
            var start = Pose.Surface;
            var end = new Rect(1, 1, ShelfLayout.Width - 2, Shelf.Height - 2);
            double t = CardPose.Segment(Shelf.Amount, 0, FrameSettled);
            Point Blend(Point first, Point last) => first + (last - first) * t;
            var a = Blend(song.Place(start.Box.TopLeft), list.Place(end.TopLeft));
            var b = Blend(song.Place(start.Box.BottomRight), list.Place(end.BottomRight));
            return new HitRegion(UiKey.Surface, new Rect(a, b), start.Radius * song.Scale * (1 - t) + 29 * list.Scale * t);
        }
    }

    internal bool ListInteractive => Shelf.Open && !Dock.Relocating && ListInkOpacity >= .30 &&
        (SharedGlass == null || Shelf.Amount >= FrameSettled);

    internal bool OverList(Point p)
    {
        if (Shelf.Amount <= 0 || PanelFade < .02) return false;
        // The glass outlives the list ink. Once the returning card can be
        // read, its controls must no longer be covered by the empty surface.
        if (VinylMode && !Shelf.Open && SongLayerOpacity >= .30 && InCard(p)) return false;
        if (SharedGlass is { } mask) return mask.Contains(p);
        if (Shelf.Dock != null && (ListLayerOpacity < .02 || !VinylMode && !DrawerReplacesPlayer)) return false;
        return Shelf.Contains(Shelf.Map(p));
    }

    void DrawVinylPanels(DrawingContext dc)
    {
        double fade = PanelFade;
        if (fade < 1) dc.PushOpacity(fade);
        DrawPanelLayers(dc);
        if (fade < 1) dc.Pop();
    }

    // The progress rail expands into the current queue row while the text
    // changes. All positions are a function of the same reversible spring.
    void DrawHandoff(DrawingContext dc)
    {
        if (Card is not { } card || Shelf.Frame is not { } list || Dock.Amount < .55 || Dock.WithdrawalStart >= FrameSettled) return;
        double t = Shelf.Amount;
        double opacity = CardPose.Segment(t, .14, Handoff) * (1 - CardPose.Segment(t, Handoff, FrameSettled));
        if (opacity <= .001) return;
        var start = new Rect(card.Place(new(ProgressStart, ProgressY - 2.5)), card.Place(new(ProgressEnd, ProgressY + 2.5)));
        double row = Shelf.ActiveIndex * Shelf.RowHeight - Shelf.Scroll;
        bool current = Shelf.IsQueue && Shelf.ActiveIndex >= 0 && row >= 0 && row + Shelf.RowHeight <= Shelf.View + .01;
        double y = current ? Shelf.Start + row + 2 : Shelf.Start - 8;
        double h = current ? Shelf.RowHeight - 4 : 2;
        var end = new Rect(list.Place(new(36 - ShelfLayout.Left, y)), list.Place(new(530 - ShelfLayout.Left, y + h)));
        double progress = CardPose.Segment(t, .24, FrameSettled);
        Point At(Point first, Point last) => first + (last - first) * progress;
        var box = new Rect(At(start.TopLeft, end.TopLeft), At(start.BottomRight, end.BottomRight));
        double radius = Min(16 * list.Scale, box.Height / 2);
        dc.PushOpacity(opacity);
        dc.DrawRoundedRectangle(Mix(0xffd0ae, 0xffb876, 63), new Pen(B(accent, 175), 1.3 * list.Scale), box, radius, radius);
        if (current && Shelf.ActiveIndex < Shelf.Tracks.Count)
        {
            double scale = Min(list.Scale, box.Height / 26);
            double label = CardPose.Segment(t, .29, .38) * (1 - CardPose.Segment(t, .42, .54));
            if (label > 0)
            {
                dc.PushOpacity(label);
                dc.PushTransform(new TranslateTransform(box.Left + 70 * scale, box.Top + (box.Height - 24 * scale) / 2));
                dc.PushTransform(new ScaleTransform(scale, scale));
                Text(dc, Shelf.Tracks[Shelf.ActiveIndex].Title, 0, 0, 18, Mix(0xa1420a, 0xffc9a6), 304, true);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
        }
        dc.Pop();
    }

    void DrawPanelLayers(DrawingContext dc)
    {
        if (SharedGlass is { } window)
        {
            var r = window.Box;
            double scale = Shelf.Scale;
            var backdrop = new VinylPanel(Shelf.Dock!.Value.Side, r, scale);
            dc.PushTransform(new TranslateTransform(r.X, r.Y));
            dc.PushTransform(new ScaleTransform(scale, scale));
            Glass(dc, new Rect(0, 0, r.Width / scale, r.Height / scale), window.Radius / scale, panel: backdrop);
            dc.Pop(); dc.Pop();
            dc.PushClip(new RectangleGeometry(r, window.Radius, window.Radius));
            DrawHandoff(dc);
            if (CardVisible) DrawSongCard(dc, background: false);
            if (ListLayerOpacity > 0)
            {
                // While the glass is still growing, fit all five rows into it.
                // Once actionable, the rows coincide with their hit-test positions.
                bool fitting = Shelf.Amount < FrameSettled;
                if (fitting)
                {
                    var full = Shelf.Frame!.Value.Box;
                    full.Inflate(-scale, -scale);
                    double fit = Min(1, Min(r.Width / full.Width, r.Height / full.Height));
                    double dx = r.X + r.Width / 2 - fit * (full.X + full.Width / 2);
                    double dy = r.Y + r.Height / 2 - fit * (full.Y + full.Height / 2);
                    dc.PushTransform(new MatrixTransform(fit, 0, 0, fit, dx, dy));
                }
                DrawShelf(dc, background: false);
                if (fitting) dc.Pop();
            }
            dc.Pop();
            return;
        }
        DrawSongCard(dc);
        DrawShelf(dc);
    }
}
