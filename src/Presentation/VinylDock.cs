namespace SonnyWave;

internal enum VinylSide { Right, Left, Down, Up }

// A gap can prolong an existing hover but can never begin one or accept
// clicks. A plain routed hit (also used outside vinyl mode) needs no bridge.
internal readonly record struct VinylHover(bool Over, double ExitDelay = 0)
{
    internal static readonly VinylHover Crossing = new(false, .172);
    internal static readonly VinylHover Edge = new(false, .038);
    public static implicit operator VinylHover(bool over) => new(over);
}

// All coordinates are relative to the top-left of the resting disc, in design
// units. The native window can grow to the left or upwards without moving it.
internal readonly record struct VinylPanel(VinylSide Side, Rect Box, double Scale)
{
    internal const double Gap = 12;
    internal static VinylPanel Fit(Rect area, Size size, double zoom, VinylSide? preferred = null)
    {
        const double center = VinylDock.Edge / 2, rim = 108, gap = Gap, margin = 16;
        double best = double.NegativeInfinity;
        VinylPanel result = default;
        void Consider(VinylSide side, double room, double span, bool horizontal, bool positive)
        {
            double length = horizontal ? size.Width : size.Height;
            double across = horizontal ? size.Height : size.Width;
            double breadth = horizontal ? area.Height : area.Width;
            // Prioritize readability, then the side pointing towards the screen
            // center. Normalizing each axis also allows vertical choices on wide displays.
            double scale = Min(1, Min((room - rim - gap - margin) / length, (breadth - 2 * margin) / across));
            if (scale <= 0) return;
            double score = scale * 5 + (room - center) / Max(1, span - VinylDock.Edge)
                + (horizontal ? .035 : 0) + (preferred == side ? .46 : 0);
            if (score <= best) return;
            best = score;
            double start = horizontal ? area.Top : area.Left;
            double cross = Clamp(center - across * scale / 2, start + margin,
                Max(start + margin, start + breadth - across * scale - margin));
            double along = positive ? center + rim + gap : center - rim - gap - length * scale;
            var box = new Rect(horizontal ? along : cross, horizontal ? cross : along, size.Width * scale, size.Height * scale);
            result = new(side, box, scale);
        }
        Consider(VinylSide.Right, area.Right - center, area.Width, true, true);
        Consider(VinylSide.Left, center - area.Left, area.Width, true, false);
        Consider(VinylSide.Down, area.Bottom - center, area.Height, false, true);
        Consider(VinylSide.Up, center - area.Top, area.Height, false, false);
        // On tiny or heavily scaled screens let glass overlap part of the rim
        // instead of shrinking touch targets below the selectable widget sizes.
        double minimum = Min(1, Min(.68 / zoom, Min((area.Width - 2 * margin) / size.Width,
            (area.Height - 2 * margin) / size.Height)));
        if (result.Scale > 0 && result.Scale >= minimum) return result;
        double fit = minimum > 0 ? minimum : Min(area.Width / size.Width, area.Height / size.Height);
        double width = size.Width * fit, height = size.Height * fit;
        var safe = minimum > 0 ? Rect.Inflate(area, -margin, -margin) : area;
        var side = result.Scale > 0 ? result.Side : VinylSide.Down;
        var pos = new Point(side switch
        {
            VinylSide.Right => safe.Right - width,
            VinylSide.Left => safe.Left,
            _ => center - width / 2
        }, side switch
        {
            VinylSide.Down => safe.Bottom - height,
            VinylSide.Up => safe.Top,
            _ => center - height / 2
        });
        return new(side, new Rect(DesktopGeometry.Place(safe, new Size(width, height), pos, false), new Size(width, height)), fit);
    }

    // Opacity, travel and scale share a timeline. Grow from the edge
    // facing the vinyl. Input maps through the exact transform of this frame.
    internal VinylPanel At(double progress)
    {
        if (progress >= 1) return this;
        double t = 1 - progress, k = 1 - .065 * t, travel = 10 * t * Scale;
        double dw = Box.Width * (1 - k), dh = Box.Height * (1 - k);
        double dx = Side switch { VinylSide.Left => dw + travel, VinylSide.Right => -travel, _ => dw / 2 };
        double dy = Side switch { VinylSide.Up => dh + travel, VinylSide.Down => -travel, _ => dh / 2 };
        return new(Side, new Rect(Box.X + dx, Box.Y + dy, Box.Width * k, Box.Height * k), Scale * k);
    }

    internal Point Map(Point p) => new((p.X - Box.Left) / Scale, (p.Y - Box.Top) / Scale);
    internal Point Place(Point p) => new(Box.Left + p.X * Scale, Box.Top + p.Y * Scale);
}

internal sealed class VinylDock
{
    internal const double Edge = 248, CardWidth = 348, CardHeight = 208;
    internal static readonly Rect Rest = new(0, 0, Edge, Edge);
    internal Rect Bounds { get; private set; } = Rest;
    internal VinylPanel? Info { get; private set; }
    // Keep one transparent surface for the resting disc and its song card.
    // Only Info participates in painting and hit testing.
    internal VinylPanel? CardSlot { get; private set; }
    internal void ShowCard(bool visible) => Info = visible ? CardSlot : null;
    internal double Amount { get; private set; }
    internal bool Open { get; private set; }
    internal bool Relocating { get; private set; }
    internal bool ReturnPending { get; private set; }
    internal double WithdrawalStart { get; private set; }
    double dwell, velocity;
    readonly record struct Alignment(VinylPanel Start, VinylPanel End, VinylPanel? ListStart, VinylPanel? ListEnd);
    Alignment? alignment;
    double aligned;
    internal bool Aligning => alignment != null;

    internal void Fit(Rect area, Shelf shelf, double zoom = 1)
    {
        Relocating = false;
        alignment = null;
        Bounds = Rest;
        bool list = shelf.Open || shelf.Amount > 0;
        shelf.Dock = null;
        var info = VinylPanel.Fit(area, new(CardWidth, CardHeight), zoom);
        CardSlot = info;
        ShowCard(list || Open || Amount > 0);
        Bounds = Rect.Union(Bounds, Rect.Inflate(info.Box, 16, 16));
        if (!list) return;
        var panel = VinylPanel.Fit(area, new(ShelfLayout.Width, Shelf.Height), zoom, info.Side);
        shelf.Dock = panel;
        Bounds = Rect.Union(Bounds, Rect.Inflate(panel.Box, 16, 16));
    }

    internal void Reset(Shelf shelf)
    {
        dwell = velocity = Amount = 0;
        Relocating = Open = ReturnPending = false;
        missedHover = null;
        alignment = null;
        WithdrawalStart = 0;
        Bounds = Rest;
        CardSlot = Info = shelf.Dock = null;
    }

    // A rapid release may precede the last frame of the fold. Never paint
    // a partly visible card or a five-row list at the new edge in one frame.
    // Keep the original window inset until the layer finishes withdrawing.
    internal bool DeferDrop(Rect area, Shelf shelf, double zoom)
    {
        alignment = null;
        if (Info is not { } previous || Amount <= 0 && shelf.Amount <= 0) return false;
        var info = VinylPanel.Fit(area, new(CardWidth, CardHeight), zoom);
        var from = previous;
        var to = info;
        if (shelf.Amount > 0 && shelf.Dock is { } list)
        {
            from = list;
            to = VinylPanel.Fit(area, new(ShelfLayout.Width, Shelf.Height), zoom, info.Side);
        }
        if (from.Side == to.Side && (from.Box.TopLeft - to.Box.TopLeft).Length < 1 &&
            (from.Box.BottomRight - to.Box.BottomRight).Length < 1) return false;
        // Reposition a visible panel on its current side without folding it.
        // Retain both extents until the last frame to avoid clipping on the way.
        if (from.Side == to.Side && previous.Side == info.Side)
        {
            Relocating = false;
            aligned = 0;
            var listEnd = shelf.Dock != null
                ? VinylPanel.Fit(area, new(ShelfLayout.Width, Shelf.Height), zoom, info.Side)
                : (VinylPanel?)null;
            alignment = new(previous, info, shelf.Dock, listEnd);
            Bounds = Rect.Union(Bounds, Rect.Inflate(info.Box, 16, 16));
            if (listEnd is { } end) Bounds = Rect.Union(Bounds, Rect.Inflate(end.Box, 16, 16));
            return true;
        }
        if (shelf.Amount > 0) ReturnFromList(false, shelf.Amount);
        Relocating = true;
        return true;
    }

    internal void Align(Shelf shelf, double dt, bool off)
    {
        if (alignment is not { } a) return;
        aligned = off ? 1 : Min(1, aligned + dt / .12);
        double t = Motion.Smooth(aligned);
        Point Between(Point start, Point end) => start + (end - start) * t;
        VinylPanel Move(VinylPanel start, VinylPanel end) => new(start.Side,
            new Rect(Between(start.Box.TopLeft, end.Box.TopLeft), Between(start.Box.BottomRight, end.Box.BottomRight)),
            start.Scale + (end.Scale - start.Scale) * t);
        Info = Move(a.Start, a.End);
        if (a.ListStart is { } from && a.ListEnd is { } to) shelf.Dock = Move(from, to);
        if (aligned >= 1) alignment = null;
    }

    internal void FinishDrop(bool over)
    {
        Relocating = ReturnPending = false;
        WithdrawalStart = 0;
        Open = over;
        Amount = velocity = dwell = 0;
    }

    internal void ListChanged(bool open)
    {
        missedHover = null;
        ReturnPending = !open;
    }

    // Decide the destination on the first frame, even when the user
    // reverses the opening spring before it has reached its endpoint.
    internal void ReturnFromList(bool over, double listAmount = 1)
    {
        ReturnPending = false;
        if (listAmount < 1)
        {
            // Keep the existing outline. If the pointer left, withdraw the
            // partially visible material without revealing the song again.
            if (!over && Amount > 0 && listAmount > 0)
                WithdrawalStart = Max(WithdrawalStart, listAmount);
            return;
        }
        WithdrawalStart = 0;
        Open = over;
        Amount = over ? 1 : 0;
        dwell = velocity = 0;
    }

    // A card moving across a stationary pointer must not reopen itself.
    // Resolve hover against the resting silhouettes; hit testing buttons
    // still uses the actual animated glass for the current frame.
    Point? missedHover;
    internal VinylHover HoverAt(Point cursorPixels, bool routed, bool restingTarget, VinylHover miss)
    {
        if (!routed || !restingTarget)
        {
            // WPF can briefly drop IsMouseOver as the hit geometry changes.
            // Use the same bounded grace as a crossing, never a new enter.
            if (Open && restingTarget && Amount < .20) return true;
            if (!Open) return false;
            missedHover = cursorPixels;
            return restingTarget ? VinylHover.Crossing : miss;
        }
        // A sustained loss (e.g. native rounding at the rim) can make
        // only the smaller window hit. A resize alone cannot re-arm it.
        if (!Open && missedHover == cursorPixels) return false;
        missedHover = null;
        return true;
    }

    const double Enter = .012, Reveal = .171, Hide = .167, Response = .011;
    internal bool Step(double dt, VinylHover hover, bool keep, bool off)
    {
        bool wanted = hover.Over || keep;
        if (wanted == Open) dwell = 0;
        else
        {
            // Debounce a cold entry only. A clear departure or reversal acts
            // immediately, even if the last sample was inside the corridor.
            double wait = wanted ? (keep || Amount > 0 ? 0 : Enter) : hover.ExitDelay;
            double before = Min(dt, Max(0, wait - dwell));
            if (before > 0) Advance(before, off);
            dwell += before;
            dt -= before;
            if (dwell >= wait)
            {
                Open = wanted;
                dwell = 0;
            }
        }
        Advance(dt, off);
        return Amount != (Open ? 1 : 0) || wanted != Open;
    }

    // A moving disc has no hover target. Keep its host bounds until drop so
    // changing sides never moves the point under the finger.
    internal bool Carry(double dt, bool off)
    {
        missedHover = null;
        Open = false;
        dwell = 0;
        Advance(dt, off, true);
        return Amount > 0;
    }

    void Advance(double dt, bool off, bool carrying = false)
    {
        double goal = Open ? 1 : 0;
        if (off || Amount == goal)
        {
            Amount = goal;
            velocity = 0;
            return;
        }
        // Integrate the actual elapsed time on each side of the dwell boundary.
        // Keeping velocity through a reversal avoids a restart or a position jump.
        double target = Open ? 1 / Reveal : -1 / (carrying ? .112 : Hide);
        double next = target + (velocity - target) * Exp(-dt / Response);
        Amount = Clamp(Amount + target * dt + (velocity - next) * Response, 0, 1);
        velocity = Amount is 0 or 1 ? 0 : next;
    }
}
