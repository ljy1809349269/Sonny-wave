using System.Globalization;

namespace SonnyWave;

internal sealed partial class Face
{
    internal MotionQuality Quality;
    internal double OpacityPreference = 1;
    internal bool TintFromArt = true;
    string identity;
    ImageBrush? outgoing;
    uint accent = AlbumPalette.Orange, startAccent = AlbumPalette.Orange, goalAccent = AlbumPalette.Orange;
    bool tinted => accent != AlbumPalette.Orange;
    uint actionColor => tinted ? AlbumPalette.Blend(accent, 0x122038, .23) : AlbumPalette.Orange;
    double blend = 1, loadingAngle, sourceOpacity, hoverClock;
    readonly TitleScroll marquee = new();
    internal double Controls;
    readonly double[] heatVelocity = new double[UiKey.Gain+1];
    FormattedText? longTitle;
    Brush? titleInk;
    DrawingGroup? scrollingTitle;
    double titleDpi;
    int titleSize;
    string? titleValue;
    static readonly LinearGradientBrush edgeLight = EdgeLight();
    static LinearGradientBrush EdgeLight()
    {
        var brush = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Transparent, 0), new(Color.FromArgb(183,255,255,255), .19),
            new(Colors.Transparent, .41), new(Colors.Transparent, .66),
            new(Color.FromArgb(144,221,247,255), .82), new(Colors.Transparent, 1)
        }, 62);
        brush.Freeze();
        return brush;
    }
    internal void UpdateColor()
    {
        var target = TintFromArt ? AlbumPalette.Pick(shown) : AlbumPalette.Orange;
        if (target == goalAccent) return;
        startAccent = accent; goalAccent = target;
        blend = 0;
    }

    // Exact critically damped motion. Preserve velocity when the pointer
    // changes targets mid-frame and stop requesting frames once settled.
    internal bool AdvanceFeedback(double dt, bool off)
    {
        const double rate = 51;
        double decay = Exp(-rate * dt);
        bool moving = false;
        for (int i = 0; i < Heat.Length; i++)
        {
            double goal = Hover == i ? 1 : 0;
            double delta = Heat[i] - goal;
            if (delta == 0 && heatVelocity[i] == 0) continue;
            double travel = (heatVelocity[i] + rate * delta) * dt;
            heatVelocity[i] = (heatVelocity[i] - rate * travel) * decay;
            Heat[i] = Clamp(goal + (delta + travel) * decay, 0, 1);
            if (off || Abs(Heat[i] - goal) < .005 && Abs(heatVelocity[i]) < .3)
            {
                Heat[i] = goal;
                heatVelocity[i] = 0;
            }
            else moving = true;
        }
        return moving;
    }

    internal bool AdvanceDetails(double dt)
    {
        bool animate = Quality != MotionQuality.Off;
        if (Motion.Exchange >= 1) outgoing = null;
        if (blend < 1)
        {
            blend = animate ? Min(1, blend + dt / .53) : 1;
            accent = AlbumPalette.Blend(startAccent, goalAccent, Motion.Smooth(blend));
        }
        if (Player.Busy && animate) loadingAngle = (loadingAngle + dt * 260) % 360;
        bool hovered = IsMouseOver || IsMouseCaptured;
        if (hovered) hoverClock += dt;
        else hoverClock = 0;
        bool showSource = Layout == PlayerLayout.Full && hovered && hoverClock > .48 && VolumeLife <= 0 && !Shelf.Open;
        double Approach(double from, double target, double response)
        {
            if (!animate) return target;
            var value = from + (target - from) * (1 - Exp(-dt / response));
            return Abs(value - target) < .006 ? target : value;
        }
        // Only the compact disc has a floating transport. Moving an invisible
        // control layer on the hover vinyl kept hitting the mouse after settle.
        Controls = Layout == PlayerLayout.Disc ? Approach(Controls, hovered ? 1 : 0, .052) : 0;
        sourceOpacity = Approach(sourceOpacity, showSource ? 1 : 0, .086);
        bool roll = animate && (Player.Playing || hovered) && Layout != PlayerLayout.Disc && (!VinylMode || CardVisible) && titleOverflow > 0;
        if (roll) marquee.Step(dt, titleOverflow);
        if (!animate) marquee.Reset();
        return blend < 1 || roll || (Player.Busy && animate) || Layout == PlayerLayout.Full && hovered && hoverClock <= .48 ||
            Controls is > 0 and < 1 || sourceOpacity is > 0 and < 1;
    }
    double titleOverflow;
    void SongTitle(DrawingContext dc, double x, double y, int size, Brush color, double width)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string value = Player.Title;
        if (longTitle == null || value != titleValue || size != titleSize || dpi != titleDpi)
        {
            if (value != titleValue || size != titleSize) marquee.Reset();
            titleSize = size; titleValue = value; titleDpi = dpi;
            titleInk = color;
            scrollingTitle = null;
            var clean = value.Replace('\r', ' ').Replace('\n', ' ');
            longTitle = new FormattedText(clean, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Bold, size, color, dpi)
            { MaxLineCount = 1, Trimming = TextTrimming.None };
        }
        titleOverflow = Max(0, longTitle.WidthIncludingTrailingWhitespace - width);
        if (titleOverflow <= 0 || Quality == MotionQuality.Off)
        {
            marquee.Reset();
            if (VinylMode) CardText(dc, Field.Title, value, x, y, size, color, (int)width, true);
            else Text(dc, value, x, y, size, color, (int)width, true);
            return;
        }
        // Start and end each pass at rest. Reversal avoids a jump between two copies
        // of the same title, including when playback pauses in the middle of a word.
        dc.PushClip(new RectangleGeometry(new Rect(x - 1, y - 2, width + 2, size * 1.56)));
        if (color != titleInk) { longTitle.SetForegroundBrush(color); titleInk = color; scrollingTitle = null; }
        var origin = new Point(x - marquee.Offset(titleOverflow), y);
        if (VinylMode)
        {
            if (scrollingTitle == null)
            {
                scrollingTitle = new DrawingGroup();
                using (var ink = scrollingTitle.Open()) ink.DrawText(longTitle, default);
                scrollingTitle.Freeze();
            }
            dc.PushTransform(new TranslateTransform(origin.X,origin.Y));
            dc.DrawDrawing(scrollingTitle);
            dc.Pop();
        }
        else dc.DrawText(longTitle,origin);
        dc.Pop();
    }

    void Compact(DrawingContext dc)
    {
        bool mini = Layout == PlayerLayout.Mini;
        var ink = Mix(0x172639, 0xfafcff);
        var text = Mix(0x425973, 0xd0e1f1);
        if (mini)
        {
            Glass(dc, Panel, 38);
            SongTitle(dc, 126, 33, 21, ink, 117);
            Text(dc, VolumeLife > 0 && VolumeLevel is Level level ? level.Muted ? "已静音" : $"音量  {level.Value:P0}" :
                Player.Artist, 127, 63, 15, text, 114);
            double fraction = Seeking ?? Player.Progress;
            dc.DrawRoundedRectangle(Mix(0x405574, 0xeef5ff, 46), null, new Rect(ProgressStart, ProgressY - 2, (ProgressEnd - ProgressStart), 4), 2, 2);
            double distance = (ProgressEnd - ProgressStart) * fraction;
            dc.DrawRoundedRectangle(B(accent), null, new Rect(ProgressStart, ProgressY - 2, distance, 4), 2, 2);
            if (Seeking.HasValue || Hover == UiKey.Seek)
                dc.DrawEllipse(B(accent), null, new Point(ProgressStart + distance, ProgressY), 5, 5);
        }
        Record(dc);
        if (!mini && Controls > 0)
        {
            dc.PushOpacity(Controls);
            dc.DrawRoundedRectangle(B(0x102337, 212), new Pen(B(0xffffff, 84), 1), new Rect(40, 93, 168, 62), 31, 31);
            dc.Pop();
        }
        if (mini || Controls > 0)
        {
            if (!mini) dc.PushOpacity(Controls);
            for (int i = 0; i < 3; i++)
            {
                dc.PushTransform(new TranslateTransform(ButtonX(i), ButtonY));
                double scale = (1 + Heat[i] * .09 - (Down == i ? .08 : 0)) * .87;
                dc.PushTransform(new ScaleTransform(scale, scale));
                if (i == 1)
                {
                    dc.DrawEllipse(B(actionColor), null, new Point(), 24, 24);
                    Play(dc, Brushes.White);
                }
                else
                {
                    dc.PushTransform(new ScaleTransform(i == 0 ? -.9 : .9, .9));
                    Brush fg = mini ? ink : Brushes.White;
                    dc.DrawGeometry(fg, new Pen(fg, 1.5) { LineJoin = PenLineJoin.Round }, next);
                    dc.DrawRoundedRectangle(fg, null, new Rect(6, -10, 3.5, 20), 1.75, 1.75);
                    dc.Pop();
                }
                dc.Pop(); dc.Pop();
            }
            if (!mini) dc.Pop();
        }
        if (NoticeLife > 0 || !mini && VolumeLife > 0 && VolumeLevel != null)
        {
            var message = NoticeLife > 0 ? Notice : VolumeLevel!.Value.Muted ? "已静音" : $"音量  {VolumeLevel.Value.Value:P0}";
            double y = mini ? 2 : 173;
            var box = mini ? new Rect(37, y, 336, 31) : new Rect(22, y, 204, 31);
            dc.DrawRoundedRectangle(B(0x142238, 233), null, box, 15, 15);
            Text(dc, message, box.Left + 13, y + 4, 15, Brushes.White, (int)box.Width - 21);
        }
    }
}
