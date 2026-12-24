namespace SonnyWave;

internal sealed partial class Face
{
    internal readonly VinylDock Dock = new();
    internal bool VinylMode => Layout == PlayerLayout.HoverVinyl;
    internal double CanvasScale => ActualWidth / (VinylMode ? Dock.Bounds.Width : DesignWidth);
    internal double CardAmount => Dock.Amount;
    internal bool CardVisible => Dock.Info != null && CardAmount > 0 && SongLayerOpacity > 0;
    internal VinylPanel? Card => Dock.Info?.At(CardPose.Growth(CardAmount));
    internal CardPose Pose => new(Card.GetValueOrDefault(), CardAmount);
    static readonly Rect QueueBadge = new(244, 19, 81, 34);
    // One vector drawing per field, independent of card motion. Replacing a
    // title or a clock tick never grows the cache. Do not rasterize the type.
    enum Field { Title, Byline, Queue, Level, Position, Duration, Hint, Count }
    readonly record struct LabelKey(string Value, Point Origin, int Size, Brush Ink, int Width, bool Bold, double Dpi);
    readonly (LabelKey Key, DrawingGroup? Glyphs)[] cardLabels = new (LabelKey, DrawingGroup?)[(int)Field.Count];
    void CardText(DrawingContext dc, Field field, string value, double x, double y, int size, Brush color, int width, bool bold = false)
    {
        ref var slot = ref cardLabels[(int)field];
        var key = new LabelKey(value,new(x,y),size,color,width,bold,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (slot.Glyphs == null || slot.Key != key)
        {
            var glyphs = new DrawingGroup();
            using (var ink = glyphs.Open()) Text(ink,value,x,y,size,color,width,bold);
            glyphs.Freeze();
            slot = (key,glyphs);
        }
        dc.DrawDrawing(slot.Glyphs);
    }
    const int BarCount = 61;
    static readonly double[] barEnvelope = Enumerable.Range(1, BarCount)
        .Select(i => Pow(Sin(i * PI / (BarCount + 1)), .55)).ToArray();
    internal const double CardVolumeY = 69;

    internal CardPart Part(int key) => Part(Pose, key);
    CardPart Part(CardPose pose, int key)
    {
        Point pivot = key switch
        {
            UiKey.Previous or UiKey.Play or UiKey.Next => new(ButtonX(key), ButtonY),
            UiKey.Seek => new(174, ProgressY),
            UiKey.Library => LibraryButton,
            UiKey.Speaker => Speaker,
            UiKey.Gain => new(174, CardVolumeY),
            UiKey.Queue => new(284, 36),
            _ => new(120, 32)
        };
        return pose.Part(key, pivot);
    }
    internal Point CardPoint(Point point, int key) => VinylMode && Card is { } c ? Part(key).Map(c.Map(point)) : point;
    internal bool InCard(Point p) => CardVisible && Pose.Opacity * SongLayerOpacity * PanelFade > .02 &&
        Pose.Surface.Contains(Pose.Panel.Map(p)) && (SharedGlass is not { } clip || clip.Contains(p));

    internal int HitCard(Point point)
    {
        if (!InCard(point)) return UiKey.Outside;
        if (Dock.Relocating || Dock.WithdrawalStart > 0 || Shelf.Open || SongLayerOpacity < .30) return UiKey.Surface;
        return HitPlayer(Pose.Panel.Map(point));
    }

    static string CardTime(double time)
    {
        int seconds = (int)Clamp(double.IsFinite(time) ? time : 0, 0, 359999);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" :
            $"{seconds / 60}:{seconds % 60:00}";
    }
    void DrawCardLevel(DrawingContext dc, Level level, Brush ink, Brush muted)
    {
        var track = new Rect(GainStart, CardVolumeY - 2.5, GainEnd - GainStart, 5);
        dc.DrawRoundedRectangle(Mix(0x7a96aa, 0xe4f1ff, 90), null, track, 3, 3);
        var fill = level.Muted ? muted : B(accent);
        track.Width *= level.Value;
        dc.DrawRoundedRectangle(fill, null, track, 3, 3);
        dc.DrawEllipse(fill, null, new Point(track.Right, CardVolumeY), 6, 6);
        CardText(dc, Field.Level, $"{level.Value:P0}", GainEnd + 12, CardVolumeY - 12, 16, ink, 56, true);
    }

    void DrawQueueBadge(DrawingContext dc, Brush ink)
    {
        var badge = QueueBadge;
        if (Down == UiKey.Queue) badge.Offset(0, 1);
        var fill = Down == UiKey.Queue ? Mix(0xffceb0, 0x815035) :
            Hover == UiKey.Queue ? Mix(0xffffff, 0x546c87, 205) : B(0xffffff, (int)(115 - D * 79));
        dc.DrawRoundedRectangle(fill, null, badge, 17, 17);
        var icon = Hover == UiKey.Queue ? Mix(0xaf480e, 0xffc294) : ink;
        for (int i = -1; i < 2; i++)
        {
            double y = badge.Top + 17 + i * 5;
            dc.DrawEllipse(icon, null, new Point(badge.Left + 14, y), 1.2, 1.2);
            dc.DrawRoundedRectangle(icon, null, new Rect(badge.Left + 18, y - .9, 11, 1.8), 1, 1);
        }
        CardText(dc, Field.Queue, "队列", badge.Left + 36, badge.Top + 5, 16, icon, 38, true);
    }
    void DrawBooks(DrawingContext dc, Brush ink, Brush muted)
    {
        // Books distinguish the library from the queue's list icon.
        dc.PushTransform(new TranslateTransform(LibraryButton.X, LibraryButton.Y));
        if (Down == UiKey.Library) dc.PushTransform(new ScaleTransform(.88, .88));
        if (Heat[UiKey.Library] > 0) dc.DrawEllipse(B(0xffffff, (int)(90 * Heat[UiKey.Library])), null, new Point(), 20, 20);
        var pen = new Pen(Hover == UiKey.Library ? ink : muted, 2.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int i = -9; i <= 1; i += 5) dc.DrawLine(pen, new Point(i, -8), new Point(i, 8));
        dc.DrawLine(pen, new Point(5, -8), new Point(10, 8));
        if (Down == UiKey.Library) dc.Pop();
        dc.Pop();
    }
    void DrawCardTrack(DrawingContext dc, Brush muted)
    {
        double fraction = Seeking ?? Player.Progress;
        double width = ProgressEnd - ProgressStart;
        double position = ProgressStart + width * fraction;
        var remaining = Mix(0x405574, 0xeef5ff, 60);
        var played = B(accent);
        double visibility = Player.Linked || Quality == MotionQuality.Off || Seeking.HasValue
            ? 0 : (1 - Heat[UiKey.Seek]) * Min(1, Motion.Levels.Max() * 5);
        if (visibility < 1)
        {
            dc.PushOpacity(1 - visibility);
            dc.DrawRoundedRectangle(remaining, null, new Rect(ProgressStart, ProgressY - 2.5, width, 5), 3, 3);
            dc.DrawRoundedRectangle(played, null, new Rect(ProgressStart, ProgressY - 2.5, width * fraction, 5), 3, 3);
            dc.Pop();
        }
        if (visibility > 0)
        {
            // The bars sample the same smoothed bands as the main vinyl deck.
            // A silent / remote track has an ordinary, precise time axis.
            dc.PushOpacity(visibility);
            const int middle = BarCount / 2;
            double stride = (width - 3) / (BarCount - 1);
            for (int i = 0; i < BarCount; i++)
            {
                double index = (double)Abs(i - middle) * (Motion.Levels.Length - 1) / middle;
                int lo = (int)index, hi = Min(lo + 1, Motion.Levels.Length - 1);
                double peak = Motion.Levels[lo] + (Motion.Levels[hi] - Motion.Levels[lo]) * (index - lo);
                double height = 4 + 18 * Min(1, peak) * barEnvelope[i];
                double x = ProgressStart + stride * i;
                dc.DrawRoundedRectangle(x + 1.5 <= position ? played : remaining, null, new Rect(x, ProgressY - height / 2, 3, height), 1.5, 1.5);
            }
            dc.Pop();
        }
        double knob = Seeking.HasValue ? 6 : 6 * Heat[UiKey.Seek];
        if (knob > 0) dc.DrawEllipse(played, null, new Point(position, ProgressY), knob, knob);
        CardText(dc, Field.Position, CardTime(fraction * Player.Duration), 25, 112, 14, muted, 66);
        string end = Player.Duration > 0 ? CardTime(Player.Duration) : "–:––";
        CardText(dc, Field.Duration, end, 323 - end.Length * 7.6, 112, 14, muted, 70);
        string? hint = Hover switch
        {
            UiKey.Previous => "上一首",
            UiKey.Play => Player.Busy ? "取消加载" : Player.Playing ? "暂停" : "播放",
            UiKey.Next => "下一首",
            UiKey.Library => "音乐库",
            UiKey.Speaker => VolumeLevel is { Muted: true } ? "取消静音" : "音量",
            _ => null
        };
        if (hint != null) CardText(dc, Field.Hint, hint, 174 - hint.Length * 7, 112, 14, muted, 85);
    }

    void DrawSongCard(DrawingContext dc, bool background = true)
    {
        if (!CardVisible) return;
        var pose = Pose;
        var card = pose.Panel;
        var mask = pose.Mask();
        dc.PushOpacity(pose.Opacity * SongLayerOpacity);
        dc.PushTransform(new TranslateTransform(card.Box.X, card.Box.Y));
        dc.PushTransform(new ScaleTransform(card.Scale, card.Scale));
        if (background) Glass(dc, mask.Rect, mask.RadiusX, panel: card);
        dc.PushClip(mask);
        if (pose.Phase < .43 && Quality != MotionQuality.Off)
        {
            // The little aperture carries the opening pulse, then gives way
            // to the full, audio-driven progress display below the byline.
            var box = mask.Rect;
            double t = pose.Phase;
            double opacity = CardPose.Segment(t, .02, .12) * (1 - CardPose.Segment(t, .29, .43));
            double spacing = 4.4 + 3 * CardPose.Segment(t, .10, .42);
            dc.PushOpacity(opacity);
            for (int i = -2; i <= 2; i++)
            {
                double peak = CardPose.Segment(t, .055 + .02 * i, .21 + .02 * i) * (1 - CardPose.Segment(t, .21 + .02 * i, .40 + .02 * i));
                double h = 4 + peak * (20 - 5 * Abs(i));
                var pulse = new Rect(box.X + box.Width / 2 + i * spacing - 1.8, box.Y + box.Height / 2 - h / 2, 3.6, h);
                dc.DrawRoundedRectangle(B(accent), null, pulse, 1.8, 1.8);
            }
            dc.Pop();
        }
        if (pose.Phase < 1 && Quality == MotionQuality.Smooth)
        {
            var v = pose.Direction;
            double t = CardPose.Segment(pose.Phase, .08, .92);
            var p = new Point(174, 104) + v * (570 * (t - .5));
            dc.PushTransform(new RotateTransform(pose.Rotation + 17, p.X, p.Y));
            dc.PushOpacity(.54 * Sin(PI * t));
            dc.DrawRectangle(edgeLight, null, new Rect(p.X - 62, p.Y - 240, 124, 480));
            dc.Pop(); dc.Pop();
        }
        var ink = Mix(0x15263a, 0xf7fbff);
        var muted = Mix(0x425975, 0xcddff1);
        void Draw(int id)
        {
            var item = Part(pose, id);
            if (item.Opacity <= 0) return;
            item.Begin(dc);
            switch (id)
            {
                case UiKey.Outside: SongTitle(dc, 23, 15, 27, ink, 209); break;
                case UiKey.Gain:
                    if (VolumeLife > 0 && VolumeLevel is Level level) DrawCardLevel(dc, level, ink, muted);
                    else CardText(dc, Field.Byline, NoticeLife > 0 ? Notice : Player.Byline, 25, 54, NoticeLife > 0 ? 16 : 20, muted, 298);
                    break;
                case UiKey.Queue: DrawQueueBadge(dc, ink); break;
                case UiKey.Seek: DrawCardTrack(dc, muted); break;
                case UiKey.Speaker: DrawVolume(dc, ink, muted); break;
                case UiKey.Library: DrawBooks(dc, ink, muted); break;
                default: Button(dc, id, ink); break;
            }
            item.End(dc);
        }
        Draw(UiKey.Outside); Draw(UiKey.Gain); Draw(UiKey.Queue); Draw(UiKey.Seek);
        Draw(UiKey.Speaker); Draw(UiKey.Previous); Draw(UiKey.Play); Draw(UiKey.Next); Draw(UiKey.Library);
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }
}
