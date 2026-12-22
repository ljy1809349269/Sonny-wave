namespace SonnyWave;

// One pose supplies both drawing and inverse pointer mapping. This matters
// when a user starts seeking before the other controls have settled.
internal readonly record struct CardPart(Point Pivot, Vector Offset, double Scale, double Opacity)
{
    internal Point Place(Point p) => Pivot + (p - Pivot) * Scale + Offset;
    internal Point Map(Point p) => Pivot + (p - Pivot - Offset) / Scale;
    internal bool Ready => Opacity >= .18;
    internal bool Moving => Opacity != 1 || Scale != 1 || Offset.X != 0 || Offset.Y != 0;
    internal void Begin(DrawingContext dc)
    {
        if (!Moving) return;
        dc.PushOpacity(Opacity);
        dc.PushTransform(new TranslateTransform(Offset.X, Offset.Y));
        dc.PushTransform(new ScaleTransform(Scale, Scale, Pivot.X, Pivot.Y));
    }
    internal void End(DrawingContext dc)
    {
        if (Moving) { dc.Pop(); dc.Pop(); dc.Pop(); }
    }
}

internal readonly record struct CardPose(VinylPanel Panel, double Phase)
{
    internal static double Segment(double time, double start, double end) => Motion.Smooth((time - start) / (end - start));
    internal static double Growth(double time) => Segment(time, .025, .59);
    internal double Opacity => Segment(Phase, 0, .20);
    internal Vector Direction => Panel.Side switch
    {
        VinylSide.Left => new(-1, 0),
        VinylSide.Up => new(0, -1),
        VinylSide.Down => new(0, 1),
        _ => new(1, 0)
    };
    internal double Rotation => Panel.Side switch
    {
        VinylSide.Left => 180,
        VinylSide.Up => -90,
        VinylSide.Down => 90,
        _ => 0
    };

    // The glass starts as a lens, aligned to the point on the rim facing the
    // available space. It stretches along the opening axis before thickening.
    internal Rect Aperture
    {
        get
        {
            const double w = VinylDock.CardWidth, h = VinylDock.CardHeight, seed = 42;
            if (Phase >= .54) return new(0, 0, w, h);
            var center = Panel.Map(new Point(124, 124));
            var v = Direction;
            double along = Segment(Phase, .025, .485), cross = Segment(Phase, .075, .54);
            double x = v.X == 0 ? cross : along;
            double y = v.Y == 0 ? cross : along;
            double startX = v.X switch { > 0 => 0, < 0 => w - seed, _ => Clamp(center.X - seed / 2, 0, w - seed) };
            double startY = v.Y switch { > 0 => 0, < 0 => h - seed, _ => Clamp(center.Y - seed / 2, 0, h - seed) };
            return new(startX * (1 - x), startY * (1 - y), seed + (w - seed) * x, seed + (h - seed) * y);
        }
    }

    internal HitRegion Surface
    {
        get
        {
            var box = Aperture;
            double radius = Min(Min(box.Width, box.Height) / 2, 30 + 22 * (1 - Segment(Phase, .32, .70)));
            return new HitRegion(UiKey.Surface, box, radius);
        }
    }
    internal RectangleGeometry Mask()
    {
        var surface = Surface;
        return new RectangleGeometry(surface.Box, surface.Radius, surface.Radius);
    }

    internal CardPart Part(int id, Point pivot)
    {
        if (Phase >= 1) return new(pivot, default, 1, 1);
        var direction = Direction;
        double distance = direction.X == 1 ? pivot.X / VinylDock.CardWidth :
            direction.X == -1 ? 1 - pivot.X / VinylDock.CardWidth :
            direction.Y == 1 ? pivot.Y / VinylDock.CardHeight : 1 - pivot.Y / VinylDock.CardHeight;
        bool button = id is UiKey.Previous or UiKey.Play or UiKey.Next or UiKey.Library or UiKey.Speaker or UiKey.Queue;
        double start = (id switch
        {
            UiKey.Outside => .285,
            UiKey.Gain => .35,
            UiKey.Queue => .345,
            UiKey.Seek => .38,
            UiKey.Play => .385,
            _ => .415
        }) + distance * (button ? .145 : .065);
        double t = Clamp((Phase - start) / (button ? .41 : .325), 0, 1);
        var alpha = Motion.Smooth(t / .63);
        // A small, damped overshoot on physical buttons. Lettering never
        // stretches. The tail has zero speed at both ends of its travel.
        double settle = t >= 1 ? 1 : Motion.Smooth(t / .76)
            + (button ? .078 : .028) * Pow(Sin(PI * Motion.Smooth((t - .40) / .60)), 2);
        var offset = direction * ((settle - 1) * (button ? 13 : 10));
        if (button && direction.X != 0) offset.Y += (1 - settle) * 5;
        if (id is UiKey.Outside or UiKey.Gain or UiKey.Seek or UiKey.Queue)
        {
            var box = Aperture;
            // Headings ride the opening edge so a tall title never has its
            // ascenders clipped. Do not reveal a long byline through a slit.
            if (id == UiKey.Outside)
            {
                offset.X = Clamp(offset.X + box.Left, box.Left - 5, Max(box.Left - 5, box.Right - 242));
                offset.Y = Max(offset.Y + box.Top, box.Top);
                alpha *= Segment(box.Width, 240, 282);
            }
            if (id is UiKey.Gain or UiKey.Seek)
            {
                if (id == UiKey.Gain) offset.Y += box.Top;
                alpha *= Segment(box.Width, 318, 347);
            }
            if (id == UiKey.Queue)
            {
                offset.Y = box.Top + Max(offset.Y, 0) + Min(offset.Y, 0) * Segment(Phase, .51, .73);
                alpha *= Segment(box.Right, 323, 345);
            }
        }
        return new(pivot, offset, button ? .76 + .24 * settle : 1, alpha);
    }
}

internal sealed partial class Face
{
    void DrawVinylNeedle(DrawingContext dc)
    {
        double phase = Max(Dock.Amount * PanelFade, Shelf.Amount);
        if (phase <= 0 || Dock.Info is not { } panel || M >= 1) return;
        var pose = new CardPose(panel, phase);
        dc.PushTransform(new TranslateTransform(X, Y));
        dc.PushTransform(new RotateTransform(pose.Rotation));
        // Twin reflections travel along the grooves and converge on the glass.
        // The label and the platter keep their own motor phase throughout.
        if (phase < 1)
        {
            double u = CardPose.Segment(phase, 0, .75);
            double strength = Sin(PI * CardPose.Segment(phase, 0, .88));
            double sweep = 16 + 66 * Sin(PI * u);
            if (strength > .01)
            {
                var path = new StreamGeometry();
                using (var g = path.Open())
                {
                    static Point Arc(double angle, double r) => new(r * Cos(angle * PI / 180), r * Sin(angle * PI / 180));
                    double a = 146 * (1 - u);
                    foreach (int sign in new[] { -1, 1 })
                    {
                        double r = R - 3;
                        g.BeginFigure(Arc(sign * (a + sweep), r), false, false);
                        g.ArcTo(Arc(sign * a, r), new Size(r, r), 0, false,
                            sign > 0 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise, true, false);
                    }
                }
                path.Freeze();
                dc.DrawGeometry(null, new Pen(B(accent, (int)(49 * strength)), 7), path);
                dc.DrawGeometry(null, new Pen(B(accent, (int)(210 * strength)), 2.4), path);
                dc.DrawGeometry(null, new Pen(B(0xfff2d9, (int)(193 * strength)), 1), path);
            }
        }
        double visible = CardPose.Segment(phase, .11, .38);
        if (visible > 0)
        {
            // Raise first on retraction. The pickup cannot land until the
            // horizontal swing has reached the requested groove.
            double swing = CardPose.Segment(phase, .29, .78);
            double contact = CardPose.Segment(phase, .78, 1);
            dc.PushOpacity(visible);
            dc.PushTransform(new TranslateTransform(90, -78));
            dc.PushTransform(new ScaleTransform(.855, .855));
            dc.PushTransform(new TranslateTransform(-251, -53));
            Tonearm(dc, swing, contact);
            dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
        }
        dc.Pop(); dc.Pop();
    }
}
