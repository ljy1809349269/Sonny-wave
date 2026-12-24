using System.Globalization;
using System.Windows.Input;
namespace SonnyWave;

internal sealed partial class Face : FrameworkElement
{
    internal readonly PlayerViewModel Player = new();
    internal readonly Motion Motion = new();
    internal bool Cd, Dark;
    internal BitmapSource? Wallpaper;
    internal Rect WallpaperRect;
    internal int Hover = -1, Down = -1;
    internal double? Seeking;
    internal string Notice = "";
    internal double NoticeLife;
    internal double[] Heat = new double[UiKey.Gain+1];
    internal double M => Motion.Mode;
    double D => Motion.Theme;
    internal PlayerLayout Layout;
    internal double DesignWidth => Layout switch { PlayerLayout.Mini => 410, PlayerLayout.Disc or PlayerLayout.HoverVinyl => VinylDock.Edge, _ => 570 };
    internal double DesignHeight => Layout switch { PlayerLayout.Mini => 130, PlayerLayout.Disc or PlayerLayout.HoverVinyl => VinylDock.Edge, _ => 290 };
    internal double X => Layout switch { PlayerLayout.Mini => 65, PlayerLayout.Disc or PlayerLayout.HoverVinyl => 124, _ => 145 + M };
    internal double R => Layout switch { PlayerLayout.Mini => 46, PlayerLayout.Disc or PlayerLayout.HoverVinyl => 108, _ => 126 - 29 * M };
    internal double Y => Layout switch { PlayerLayout.Mini => 65, PlayerLayout.Disc or PlayerLayout.HoverVinyl => 124, _ => 145 };
    internal double ButtonX(int index) => Layout switch
    {
        PlayerLayout.HoverVinyl => 174 + 66 * (index - 1),
        PlayerLayout.Mini => 316 + 49 * (index - 1), PlayerLayout.Disc => 124 + 54 * (index - 1),
        _ => 404 - 21 * M + (index - 1) * (78 + 5 * M)
    };
    internal double ButtonY => Layout switch { PlayerLayout.Mini => 63, PlayerLayout.HoverVinyl => 166, PlayerLayout.Disc => 124, _ => 202 - 5 * M };
    internal double ProgressStart => VinylMode ? 25 : Layout == PlayerLayout.Mini ? 127 : 293 - 26 * M;
    internal double ProgressEnd => VinylMode ? 323 : Layout == PlayerLayout.Mini ? 369 : 522 - 22 * M;
    internal double ProgressY => VinylMode ? 99 : Layout == PlayerLayout.Mini ? 94 : 155 - 10 * M;
    // The fine vinyl line lives below the digits, including the retreat
    // of the digit group while changing materials.
    internal double SeekLineY => Layout == PlayerLayout.Full && M < .5
        ? ProgressY + 18 - 16 * M : ProgressY;
    internal Rect Panel => Layout switch
    {
        PlayerLayout.Mini => new(12, 13, 386, 104),
        PlayerLayout.Disc or PlayerLayout.HoverVinyl => Rect.Empty,
        _ => new(140 - 107 * M, 56 - 24 * M, 412 + 73 * M, 178 + 48 * M)
    };
    static readonly Typeface Normal = new("Segoe UI");
    static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    readonly Dictionary<(string, int, bool, int, double), FormattedText> words = new();
    readonly Dictionary<uint, SolidColorBrush> shades = new();
    readonly LinearGradientBrush gloss = new(new GradientStopCollection
    {
        new(Color.FromArgb(66,255,255,255),0), new(Color.FromArgb(11,255,255,255),.13),
        new(Color.FromArgb(0,255,255,255),.61),new(Color.FromArgb(25,193,224,255),.92),
        new(Color.FromArgb(45,255,255,255),1)
    }, 82);
    readonly StreamGeometry next = MakeTriangle();
    ImageBrush art = Disc.Sleeve(Disc.Default);
    ImageBrush? old;
    BitmapSource? shown;
    public Face(Player p)
    {
        Player.Update(p);
        identity = Player.Identity;
        Shelf.Access = p.Access;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        SnapsToDevicePixels = false;
        Focusable = true;
        gloss.Freeze();
    }
    internal void UpdateArt()
    {
        bool different = identity != Player.Identity;
        if (different)
        {
            identity = Player.Identity;
            marquee.Reset();
            if (Quality != MotionQuality.Off && (Player.Busy || Player.Playing) && Motion.Exchange == 1)
            {
                outgoing = art;
                Motion.ChangeRecord();
            }
        }
        if (Player.Cover == shown) return;
        shown = Player.Cover;
        old = Motion.Exiting ? null : art;
        art = Disc.Sleeve(shown ?? Disc.Default);
        Motion.Swap = old == null || Quality == MotionQuality.Off ? 1 : 0;
        UpdateColor();
    }
    static StreamGeometry MakeTriangle()
    {
        var path = new StreamGeometry();
        using (var c = path.Open())
        {
            c.BeginFigure(new Point(-9, -9), true, true);
            c.LineTo(new Point(5, 0), true, false); c.LineTo(new Point(-9, 9), true, false);
        }
        path.Freeze(); return path;
    }
    SolidColorBrush B(uint rgb, int alpha = 255)
    {
        uint key = rgb | ((uint)alpha << 24);
        if (!shades.TryGetValue(key, out var b))
        {
            b = new SolidColorBrush(Color.FromArgb((byte)alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze();
            if (shades.Count > 1600) shades.Clear(); shades.Add(key, b);
        }
        return b;
    }
    SolidColorBrush Mix(uint light, uint dark, int alpha = 255)
    {
        uint C(int n) => (uint)Round(((light >> n) & 255) * (1 - D) + ((dark >> n) & 255) * D) << n;
        return B(C(16) | C(8) | C(0), alpha);
    }
    void Text(DrawingContext dc, string value, double x, double y, int size, Brush color, int width, bool bold = false, double centerHeight = 0)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var key = (value, size, bold, width, dpi);
        if (!words.TryGetValue(key, out var text))
        {
            if (words.Count > 96) words.Clear();
            text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Normal, size, color, dpi)
            {
                MaxLineCount = 1,
                MaxTextWidth = width,
                Trimming = TextTrimming.CharacterEllipsis
            };
            words.Add(key, text);
        }
        if (centerHeight>0)
        {
            x += Max(0,(width-text.Width)/2);
            y += (centerHeight-text.Height)/2;
        }
        text.SetForegroundBrush(color); dc.DrawText(text, new Point(x, y));
    }
    void Centered(DrawingContext dc,string value,Rect box,int size,Brush color,bool bold=false) =>
        Text(dc,value,box.X+4,box.Y,size,color,(int)box.Width-8,bold,box.Height);
    static Rect Box(double r, double y = 0) => new(-r, y - r, 2 * r, 2 * r);
    void Glass(DrawingContext dc, Rect rect, double corner, double offset = 0, VinylPanel? panel = null, double inset = 0)
    {
        for (int k = 1; k <= 12; k++)
        {
            var shadow = rect; shadow.Offset(0, 4); shadow.Inflate(k * .95, k);
            dc.DrawRoundedRectangle(B(0x0d2948, Max(1, 9 - k)), null, shadow, corner + k, corner + k);
        }
        dc.PushClip(new RectangleGeometry(rect, corner, corner));
        if (Wallpaper != null && !WallpaperRect.IsEmpty && WallpaperRect.Width > 0)
        {
            dc.PushOpacity(.52 * OpacityPreference);
            var wallpaper = WallpaperRect;
            if (panel is { } dock)
            {
                wallpaper.Offset(-dock.Box.X, -dock.Box.Y);
                wallpaper.Scale(1 / dock.Scale, 1 / dock.Scale);
            }
            wallpaper.Offset(inset, -offset);
            dc.DrawImage(Wallpaper, wallpaper);
            dc.Pop();
        }
        dc.DrawRectangle(Mix(0xeffaff, 0x1f3955, (int)((198 - 15 * D) * OpacityPreference)), null, rect);
        // A soft sky tint keeps the glass legible even over black wallpaper.
        dc.DrawRectangle(Mix(0xcbe7ff, 0x355477, (int)(66 * OpacityPreference)), null, rect);
        if (tinted) dc.DrawRectangle(B(accent, (int)(22 * OpacityPreference)), null, rect);
        dc.DrawRectangle(gloss, null, rect); dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(B(0xffffff, (int)(212 - 108 * D)), 1.35), rect, corner, corner);
    }
    double liftProgress;
    internal double DragLift => Motion.Smooth(liftProgress);
    internal bool AdvanceLift(double dt, bool held, bool off)
    {
        liftProgress = off ? 0 : Clamp(liftProgress + dt * (held ? 1 / .085 : -1 / .125), 0, 1);
        return liftProgress is > 0 and < 1;
    }

    // The sleeve rotates, but the moulding and the shadow do not. Retain only
    // the last settled radius. Material changes can still interpolate freely.
    sealed record DiscEdge(double Radius, double Hole, Geometry Cut, Geometry Shadow, DrawingGroup Ground, DrawingGroup Raised);
    DiscEdge? edge;
    static Geometry Ring(double outer, double inner)
    {
        var ring = new GeometryGroup { FillRule = FillRule.EvenOdd };
        ring.Children.Add(new EllipseGeometry(new Point(), outer, outer));
        ring.Children.Add(new EllipseGeometry(new Point(), inner, inner));
        ring.Freeze();
        return ring;
    }
    void ContactShadow(DrawingContext dc, double radius, bool raised)
    {
        if (raised)
        {
            for (int k = 1; k <= 9; k++)
                dc.DrawEllipse(B(0x0b1a30, 14-k), null, new Point(1,6), radius+k, radius+k);
        }
        else
        {
            for (int k = 1; k <= 12; k++)
                dc.DrawEllipse(B(0x091827, Max(1, 13 - k)), null, new Point(1, 4), radius+k, radius+k);
        }
    }
    DrawingGroup ShadowLayer(double radius, bool raised)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) ContactShadow(dc, radius, raised);
        group.Freeze();
        return group;
    }
    Geometry RecordEdge(DrawingContext dc, double r, double hole)
    {
        bool retain = Motion.Swap == 1 && M is 0 or 1;
        if (retain && (edge == null || edge.Radius != r || edge.Hole != hole))
            edge = new(r, hole, Ring(r+1,hole), Ring(r+20,r-1), ShadowLayer(r,false), ShadowLayer(r,true));
        var cached = retain ? edge : null;
        dc.PushClip(cached?.Shadow ?? Ring(r+20,r-1));
        if (cached != null) dc.DrawDrawing(cached.Ground);
        else ContactShadow(dc,r,false);
        if (DragLift > 0)
        {
            // A wider, lower shadow suggests lift without moving the grip.
            dc.PushOpacity(DragLift);
            if (cached != null) dc.DrawDrawing(cached.Raised);
            else ContactShadow(dc,r,true);
            dc.Pop();
        }
        dc.Pop();
        return cached?.Cut ?? Ring(r+1,hole);
    }

    void Record(DrawingContext dc)
    {
        double travel = Motion.Travel;
        double r = R - 1.2 * Sin(PI * Motion.Swap);
        if (travel > 0)
        {
            // The mat, center spindle and frosted CD recess remain attached to the
            // player as the sleeve tilts away. They keep the deck anchored during swaps.
            var hub = new Point(X, Y);
            dc.PushOpacity(Motion.Smooth(travel * 2));
            dc.DrawEllipse(Mix(0x38536b, 0x0f2033, 68), new Pen(B(0xffffff, 105), 1.4), hub, R - 1, R - 1);
            if (M < 1)
            {
                dc.PushOpacity(1 - M);
                dc.DrawEllipse(B(0x202938, 241), new Pen(B(0x9bafc2), 1.2), hub, R - 4, R - 4);
                for (int i = 1; i <= 6; i++)
                    dc.DrawEllipse(null, new Pen(B(0xc5d8ea, 25), 1.5), hub, R * (.29 + i * .089), R * (.29 + i * .089));
                dc.Pop();
            }
            dc.DrawEllipse(Mix(0xa4b9cb, 0x54708a), new Pen(B(0xffffff, 174), 1.2), hub, R * .19, R * .19);
            dc.DrawEllipse(B(0x53667b), null, hub, R * .104, R * .104);
            dc.DrawEllipse(B(0xe1eff7), null, hub, R * .047, R * .047);
            dc.Pop();
            double side = Motion.Exiting ? -1 : 1;
            dc.PushOpacity(Motion.Reveal);
            dc.PushTransform(new TranslateTransform(-r * travel * (.36 + M * .06), side * r * .23 * travel));
            dc.PushTransform(new ScaleTransform(1 - travel * .245, 1 - travel * .30, X, Y));
        }
        dc.PushTransform(new TranslateTransform(X, Y));
        double hole = Layout == PlayerLayout.Full ? 2 + 17 * M : r * (.016 + .164 * M);
        dc.PushClip(RecordEdge(dc, r, hole));
        if (M < 1) dc.DrawImage(Disc.Vinyl, Box(r));
        if (M > 0)
        {
            dc.PushOpacity(M);
            dc.PushTransform(new RotateTransform(5 * Sin(Motion.Angle * PI / 90)));
            dc.DrawImage(Disc.Silver, Box(r));
            dc.Pop(); dc.Pop();
        }
        double label = r * (.542 + .325 * M);
        dc.PushTransform(new RotateTransform(Motion.Angle));
        double s = Motion.Swap * Motion.Swap * (3 - 2 * Motion.Swap);
        if (Motion.Exiting && outgoing != null)
            dc.DrawEllipse(outgoing, null, new Point(), label, label);
        else
        {
            if (old != null && s < 1) dc.DrawEllipse(old, null, new Point(), label, label);
            else old = null;
            dc.PushOpacity(s);
            dc.DrawEllipse(art, null, new Point(), label, label);
            dc.Pop();
        }
        dc.Pop();
        dc.DrawEllipse(null, new Pen(B(0xffffff, 65), 1), new Point(), label, label);
        dc.Pop();
        dc.DrawEllipse(B(0xffffff, (int)(245 * (1 - M))), new Pen(B(0xffffff, 148), 1), new Point(), hole, hole);
        dc.DrawEllipse(null, new Pen(B(0xffffff, (int)(45 + 112 * M)), 1.1), new Point(), r, r);
        if (DragLift > 0)
            dc.DrawEllipse(null, new Pen(B(0xe4f5ff, (int)(144 * DragLift)), 1.6), new Point(), r - .65, r - .65);
        if (Heat[UiKey.Disc] > .006)
        {
            dc.PushOpacity(Heat[UiKey.Disc]);
            dc.DrawEllipse(null, new Pen(edgeLight, 3), new Point(), r - 2, r - 2);
            dc.Pop();
        }
        dc.Pop();
        if (travel > 0) { dc.Pop(); dc.Pop(); dc.Pop(); }
    }
    static readonly int[] Segments = [63, 6, 91, 79, 102, 109, 125, 7, 127, 111];
    static readonly (int, int, int, int)[] Lines = [(2, 0, 9, 0), (11, 2, 11, 8), (11, 12, 11, 18), (2, 20, 9, 20), (0, 12, 0, 18), (0, 2, 0, 8), (2, 10, 9, 10)];
    void Digits(DrawingContext dc, int seconds, Brush amber)
    {
        int mins = Min(99, seconds / 60);
        var pen = new Pen(amber, 2.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int digit = 0; digit < 4; digit++)
        {
            int x = 294 + digit * 16 + (digit >= 2 ? 9 : 0);
            int bits = Segments[digit switch { 0 => mins / 10, 1 => mins % 10, 2 => seconds % 60 / 10, _ => seconds % 10 }];
            for (int j = 0; j < 7; j++) if ((bits & (1 << j)) != 0)
                {
                    var (x1, y1, x2, y2) = Lines[j]; dc.DrawLine(pen, new Point(x + x1, 145 + y1), new Point(x + x2, 145 + y2));
                }
        }
        foreach (int y in new[] { 150, 160 }) dc.DrawEllipse(amber, null, new Point(327, y), 1.6, 1.6);
    }
    void Bars(DrawingContext dc)
    {
        double duration = Player.Duration;
        double frac = Seeking ?? Player.Progress;
        var amber = Mix(0xa84a0b, 0xffbe58);
        // Stagger the two displays so the line never crosses the time digits.
        if (M < .5)
        {
            double open = 1 - 2 * M;
            dc.PushOpacity(open);
            double digitShift = 8 * (open - 1);
            dc.PushTransform(new TranslateTransform(0, digitShift));
            Digits(dc, (int)(frac * duration), amber);
            for (int k = 0; k < 21; k++)
            {
                double level = Motion.Levels[Abs(k - 10) * 2] * Pow(Sin((k + 1) * PI / 22), .65);
                double h = 3 + level * 30 * Pow(Sin(PI * (k + .8) / 21.6), .6);
                var brush = !Player.Linked ? amber : k < frac * 21 ? amber : Mix(0x637589, 0xdceafd, 110);
                if (Player.Linked) h = 8;
                double x = 391 + 6.45 * k;
                if (D > 0) for (int q = 2; q <= 6; q += 2)
                        dc.DrawRoundedRectangle(B(0xff9700, (int)(D * (13 - q))), null, new Rect(x - q, 155 - h / 2 - q, 2.8 + 2 * q, h + 2 * q), q + 1, q + 1);
                dc.DrawRoundedRectangle(brush, null, new Rect(x, 155 - h / 2, 2.8, h), 1.4, 1.4);
            }
            if (Seeking.HasValue || Heat[UiKey.Seek]>.01)
            {
                dc.PushOpacity(Seeking.HasValue ? 1 : Heat[UiKey.Seek]);
                var bar=new Rect(ProgressStart,SeekLineY - digitShift - 1,ProgressEnd-ProgressStart,2);
                dc.DrawRoundedRectangle(Mix(0x637589,0xdceafd,95),null,bar,1,1);
                bar.Width*=frac;
                dc.DrawRoundedRectangle(amber,null,bar,1,1);
                dc.DrawEllipse(amber,null,new Point(bar.Right,bar.Top+1),4,4);
                dc.Pop();
            }
            dc.Pop(); dc.Pop();
        }
        if (M > .5)
        {
            double open = 1 - Pow(2 - 2 * M, 2);
            dc.PushOpacity(open);
            double x = ProgressStart, y = SeekLineY, len = ProgressEnd - x;
            dc.DrawRoundedRectangle(Mix(0x405574, 0xeef5ff, 46), null, new Rect(x, y - 3, len, 6), 3, 3);
            dc.DrawRoundedRectangle(B(tinted ? accent : 0xff803a), null, new Rect(x, y - 3, len * frac, 6), 3, 3);
            if (Hover == UiKey.Seek || Seeking.HasValue) dc.DrawEllipse(B(tinted ? accent : 0xff803a), null, new Point(x + len * frac, y), 6, 6);
            dc.Pop();
        }
    }
    void Button(DrawingContext dc, int i, Brush fg)
    {
        double heat = Heat[i], scale = 1 + .08 * heat - (Down == i ? .09 : 0);
        dc.PushTransform(new TranslateTransform(ButtonX(i), ButtonY));
        dc.PushTransform(new ScaleTransform(scale, scale));
        if (i == 1)
        {
            double r = VinylMode ? 25 : 21.5 + 8 * M;
            dc.DrawEllipse(B(0xffffff, (int)((150 - 71 * D) * M + heat * 25)), null, new Point(), r, r);
            if (tinted && M > 0) dc.DrawEllipse(B(accent, (int)(57 * M)), null, new Point(), r, r);
            dc.DrawEllipse(B(tinted ? actionColor : 0xff7026, (int)((1 - M) * 255)), null, new Point(), r, r);
            var glyph = Mix(0x122134, 0xffffff);
            dc.PushOpacity(1 - M); Play(dc, Brushes.White); dc.Pop();
            dc.PushOpacity(M); Play(dc, glyph); dc.Pop();
        }
        else
        {
            if (heat > 0) dc.DrawEllipse(B(0xffffff, (int)(84 * heat)), null, new Point(), 21, 21);
            dc.PushTransform(new ScaleTransform(i == 0 ? -1 : 1, 1));
            dc.DrawGeometry(fg, new Pen(fg, 1.5) { LineJoin = PenLineJoin.Round }, next);
            dc.DrawRoundedRectangle(fg, null, new Rect(6, -10, 3.5, 20), 1.75, 1.75);
            dc.Pop();
        }
        dc.Pop(); dc.Pop();
    }
    void Play(DrawingContext dc, Brush color)
    {
        if (Player.Busy && Quality != MotionQuality.Off)
        {
            dc.PushTransform(new RotateTransform(loadingAngle));
            for (int i = 0; i < 10; i++)
            {
                double a = 2 * PI * i / 10;
                dc.PushOpacity(.16 + .084 * i);
                dc.DrawEllipse(color, null, new Point(9 * Cos(a), 9 * Sin(a)), 1.9, 1.9);
                dc.Pop();
            }
            dc.Pop();
        }
        else if (Player.Playing)
        {
            foreach (int offset in new[] { -8, 3 }) dc.DrawRoundedRectangle(color, null, new Rect(offset, -10, 5, 20), 2.5, 2.5);
        }
        else
        {
            dc.PushTransform(new TranslateTransform(3, 0)); dc.DrawGeometry(color, new Pen(color, 2.5) { LineJoin = PenLineJoin.Round }, next); dc.Pop();
        }
    }
    internal double PlayerLayerOpacity => Shelf.Dock == null ? 1 : 1 - Motion.Smooth(Shelf.Amount / .50);
    internal bool DrawerReplacesPlayer => !VinylMode && Shelf.Dock != null && Shelf.Amount >= .30;
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0) return;
        dc.PushTransform(new ScaleTransform(CanvasScale, CanvasScale));
        if (VinylMode)
        {
            dc.PushTransform(new TranslateTransform(-Dock.Bounds.Left, -Dock.Bounds.Top));
            Record(dc);
            DrawVinylNeedle(dc);
            DrawVinylPanels(dc);
            if (!CardVisible && Shelf.Amount <= 0 && NoticeLife > 0)
            {
                var box = new Rect(12,175,DesignWidth-24,32);
                dc.DrawRoundedRectangle(B(0x142238,234),null,box,16,16);
                Centered(dc,Notice,box,14,Brushes.White);
            }
            dc.Pop(); dc.Pop();
            return;
        }
        if (Layout != PlayerLayout.Full)
        {
            Compact(dc);
            dc.Pop();
            return;
        }
        dc.PushTransform(new TranslateTransform(0, Shelf.Offset));
        bool cover = Shelf.Dock != null;
        if (cover) dc.PushOpacity(PlayerLayerOpacity);
        Glass(dc, Panel, 22 + 22 * M);
        var ink = Mix(0x17212e, 0xffffff);
        var secondary = Mix(0x334458, 0xd2e0f0);
        if (M > 0)
        {
            for (int radius = 10; radius <= 18; radius += 2)
                dc.DrawEllipse(B(tinted ? accent : 0xff752e, (int)((21 - radius) * M)), null, new Point(265, 86), radius, radius);
            dc.DrawEllipse(B(tinted ? accent : 0xff752e, (int)(255 * M)), null, new Point(265, 86), 8, 8);
        }
        SongTitle(dc, 284 + 6 * M, 58, 32, ink, 216 - 41 * M);
        DrawVolume(dc, ink, secondary);
        Bars(dc);
        for (int i = 0; i < 3; i++) Button(dc, i, ink);
        Record(dc);
        Tonearm(dc);
        DrawLibraryButton(dc);
        if (cover) dc.Pop();
        DrawShelf(dc);
        if (sourceOpacity > .01 && NoticeLife <= 0 && Shelf.Amount == 0)
        {
            dc.PushOpacity(sourceOpacity);
            dc.DrawRoundedRectangle(B(0x101f31, 211), null, new Rect(282, 254, 248, 30), 15, 15);
            Text(dc, Player.Source, 297, 258, 15, Brushes.White, 220);
            dc.Pop();
        }
        if (NoticeLife > 0 && !cover)
        {
            dc.PushOpacity(Min(1, NoticeLife * 5));
            dc.DrawRoundedRectangle(B(0x101c29, 235), null, new Rect(85, 252, 406, 35), 15, 15);
            Text(dc, Notice, 100, 256, 18, Brushes.White, 381); dc.Pop();
        }
        dc.Pop(); dc.Pop();
    }
    void Tonearm(DrawingContext dc, double swing = 1, double contact = 1)
    {
        if (M >= 1) return;
        double angle = -17 + swing * Motion.Arm * (14 + (VinylMode ? 16 : 20) * Motion.Groove);
        double raised = 1 - contact * Motion.Lift;
        dc.PushOpacity(1 - M);
        dc.PushTransform(new TranslateTransform(251, 53));
        dc.DrawEllipse(B(0x172635, 95), null, new Point(1, 3), 13, 13);
        dc.DrawEllipse(B(0x334054), new Pen(B(0xd6dfec), 1.4), new Point(), 11, 11);
        dc.PushTransform(new RotateTransform(angle));
        var a = new Point(0, -14); var b = new Point(0, 81); var c = new Point(-6, 103);
        void Tube(Brush color, double width)
        {
            var pen = new Pen(color, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(pen, a, b); dc.DrawLine(pen, b, c);
        }
        dc.PushTransform(new TranslateTransform(2 + raised * 2, 3 + raised * 3));
        Tube(B(0x0c1a2b, 67), 7);
        dc.DrawRoundedRectangle(B(0x0c1a2b, 72), null, new Rect(-12, 95, 12, 18), 3, 3);
        dc.Pop();
        Tube(B(0x465469), 5.8); Tube(B(0xdce4e9), 3.7);
        dc.DrawRoundedRectangle(B(0x465164), new Pen(B(0xbac9da), 1), new Rect(-6, -22, 12, 14), 3, 3);
        dc.DrawEllipse(B(0xc5cdd6), new Pen(B(0x667184), 1), new Point(), 7, 7);
        dc.DrawEllipse(B(0x536478), null, new Point(), 3, 3);
        dc.PushTransform(new RotateTransform(16, -5, 99));
        dc.DrawRoundedRectangle(B(0x253143), new Pen(B(0xb5c3d2), 1), new Rect(-11, 92, 12, 20), 3, 3);
        dc.DrawRoundedRectangle(B(0xff803d), null, new Rect(-9, 105, 8, 5), 1, 1);
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }
}
