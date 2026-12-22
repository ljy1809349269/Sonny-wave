using System.Diagnostics;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace SonnyWave;

// The pointer and Win32 positions are physical pixels. The grab point and
// player are in DIPs. Window origin can differ from player origin when a
// queue or a left/up hover card is open.
internal sealed class DragMotion
{
    readonly Point press;
    readonly Vector grab, inset;
    readonly Size size;
    readonly Rect desktopPixels;
    readonly double thresholdX, thresholdY;
    double elapsed, duration;
    long lastMove;
    Point released, target;
    internal const double Settle = .102;
    internal bool HoldCard { get; init; }
    internal int? DoubleClick { get; init; }
    internal bool Moving { get; private set; }
    internal bool Held { get; private set; } = true;
    internal Point Position { get; private set; }
    internal Point PointerPixels { get; private set; }
    internal bool GrabbedPlayer => grab.X >= 0 && grab.X < size.Width && grab.Y >= 0 && grab.Y < size.Height;
    internal double Scale { get; private set; }
    internal Point WindowPixels => new(Round((Position.X - inset.X) * Scale), Round((Position.Y - inset.Y) * Scale));

    internal DragMotion(Point pointer, Point origin, Vector offset, Size size, Rect desktopPixels, double scale)
    {
        press = PointerPixels = pointer;
        Scale = scale;
        Position = origin;
        grab = new Vector(pointer.X / scale - origin.X, pointer.Y / scale - origin.Y);
        inset = offset;
        this.size = size;
        this.desktopPixels = desktopPixels;
        // Match the Windows drag rectangle, with a floor for a shaky click.
        thresholdX = Max(4, SystemParameters.MinimumHorizontalDragDistance) * scale;
        thresholdY = Max(4, SystemParameters.MinimumVerticalDragDistance) * scale;
    }

    // Let input lead on pickup, then use the compositor's latest pointer.
    // If the renderer falls behind, keep moving without a queue of stale samples.
    internal bool InputDue(long now) => Held &&
        (!Moving || Stopwatch.GetElapsedTime(lastMove, now).TotalMilliseconds >= 12);

    internal bool Track(Point pointer, double scale)
    {
        if (!Held || !Moving && Abs(pointer.X - press.X) <= thresholdX &&
            Abs(pointer.Y - press.Y) <= thresholdY) return false;
        Moving = true;
        PointerPixels = pointer;
        var previous = WindowPixels;
        Scale = scale;
        // No smoothing or accumulating deltas while held. A reversal must land
        // on the new point even after skipped input messages or a DPI change.
        double x = Clamp(pointer.X / scale - grab.X, desktopPixels.Left / scale - size.Width + 80, desktopPixels.Right / scale - 80);
        double y = Clamp(pointer.Y / scale - grab.Y, desktopPixels.Top / scale - size.Height + 60, desktopPixels.Bottom / scale - 60);
        Position = new(x, y);
        if (WindowPixels == previous) return false;
        lastMove = Stopwatch.GetTimestamp();
        return true;
    }

    // Animate only the short optional alignment. Never fling the player or
    // slide it across a display gap to get it back inside the work area.
    internal bool Release(Rect bounds, bool snap, bool animate)
    {
        Held = false;
        if (!Moving) return false;
        released = Position;
        target = DesktopGeometry.Place(bounds, size, released, snap);
        var delta = target - released;
        double span = Max(Abs(delta.X), Abs(delta.Y));
        if (animate && snap && span > .5 && span <= Max(size.Width, size.Height))
        {
            // A large overhang needs a little more braking distance than
            // ordinary 18-DIP magnetic alignment. Both end at zero velocity.
            duration = Settle + Clamp((span - 18) / 200, 0, 1) * .068;
            return true;
        }
        Position = target;
        return false;
    }

    internal bool Step(double dt)
    {
        elapsed = Min(duration, elapsed + dt);
        double t = 1 - elapsed / duration;
        Position = target + (released - target) * (t * t * t);
        return elapsed < duration;
    }
}

internal sealed partial class Widget
{
    DragMotion? drag;
    IntPtr dragWindow;
    bool placingDrag;
    internal bool Dragging => drag != null;
    internal void BeginWindowDrag(Point pointer, bool holdCard = false, int? doubleClick = null)
    {
        if (S.LockPosition || drag != null || !Interaction.AcceptsPress) return;
        ++gestureRevision;
        var bounds = Forms.SystemInformation.VirtualScreen;
        var at = RestOrigin;
        dragWindow = desktop == null ? new WindowInteropHelper(this).Handle : 0;
        drag = new DragMotion(pointer, at, at - new Point(Left, Top), PlayerSize,
            new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height), DesktopScale)
        { HoldCard = holdCard, DoubleClick = doubleClick };
        occluded = false;
        Frames.Direct = true;
        Wake();
    }

    // Only an actual move event can turn a click into a drag. A render
    // tick may continue an established drag or detect a missing button-up.
    void SamplePointer(bool fromInput = false)
    {
        if (test || drag is not { Held: true } move) return;
        if (!F.IsMouseCaptured) { CancelPress(); return; }
        Point? sample = null;
        if ((fromInput ? move.InputDue(Stopwatch.GetTimestamp()) : move.Moving) &&
            DesktopLayer.TryCursorPixels(out var point)) sample = point;

        // Check the physical button AFTER the cursor read. Never pair a
        // live post-release coordinate with a stale queued button state.
        if (ApplyDragSample(sample, DesktopLayer.PrimaryButtonDown, fromInput) is int key)
        {
            // A render callback can beat the routed up event. Keep modal
            // double-click actions outside the compositor callback.
            Dispatcher.InvokeAsync(PendingDoubleClick(key));
        }
    }

    internal int? ApplyDragSample(Point? pointer, bool buttonDown, bool fromInput)
    {
        if (drag is not { Held: true } move) return null;
        if (!buttonDown) return ReleaseWindowDrag();
        if ((fromInput || move.Moving) && pointer is Point point) TrackWindowDrag(point);
        return null;
    }

    internal void TrackWindowDrag(Point pointer)
    {
        if (drag is not { Held: true } move) return;
        var before = move.Position;
        double scale = desktop != null ? move.Scale : DesktopScale;
        if (!move.Track(pointer, scale)) return;
        F.Hover = move.HoldCard ? UiKey.Surface : UiKey.Disc;
        SlideWindow(move, before);
    }

    void SlideWindow(DragMotion move, Point before)
    {
        if (!test && !DesktopLayer.Slide(desktop, dragWindow, move.WindowPixels))
        {
            CancelPress();
            return;
        }
        // Keep the blurred wallpaper registered without querying displays or
        // invalidating the visual once per axis. Frame() already redraws it.
        if (F.Wallpaper != null && !F.WallpaperRect.IsEmpty)
        {
            var change = (before - move.Position) / S.Zoom;
            F.WallpaperRect.Offset(change);
        }
    }

    Rect DropArea(DragMotion move)
    {
        // A grip inside the player should stay on the display containing
        // the pointer, even if the center is already over a monitor seam.
        // A grip on an extended panel can sit far away from the actual disc.
        if (!move.GrabbedPlayer) return BoundsOf(CurrentDisplay);
        var point = move.PointerPixels;
        return BoundsOf(Forms.Screen.FromPoint(new System.Drawing.Point((int)Round(point.X), (int)Round(point.Y))));
    }

    internal int? ReleaseWindowDrag()
    {
        // End at the last verified held position. Mouse-up must never
        // promote a click to a drag or sample a cursor already moving away.
        if (drag is not { Held: true } move) return null;
        bool settling = move.Release(move.Moving ? DropArea(move) : Rect.Empty, S.SnapEdges, S.Motion != MotionQuality.Off);
        if (F.IsMouseCaptured) F.ReleaseMouseCapture();
        if (!settling) CommitWindowDrag();
        Wake();
        return move.Moving ? null : move.DoubleClick;
    }

    internal bool AdvanceWindowDrag(double dt)
    {
        if (placingDrag || drag == null) return false;
        if (drag.Held) SamplePointer();
        else
        {
            var move = drag;
            var previous = move.WindowPixels;
            var before = move.Position;
            if (!move.Step(dt)) CommitWindowDrag();
            else if (move.WindowPixels != previous) SlideWindow(move, before);
        }
        return drag != null;
    }

    void CommitWindowDrag()
    {
        if (placingDrag || drag is not { } move) return;
        placingDrag = true;
        try
        {
            if (move.Moving && !closed)
            {
                // Synchronize WPF and the desktop layer together, then let the
                // dock choose the new direction. No resize while held.
                // Capture loss has no mouse-up to clamp an overhanging player.
                if (move.Held) move.Release(DropArea(move), false, false);
                PlacePlayer(move.Position);
            }
        }
        finally
        {
            drag = null;
            dragWindow = 0;
            Frames.Direct = false;
            placingDrag = false;
        }
        if (move.Moving && !closed) SaveAfterGesture();
    }
}
