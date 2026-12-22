namespace SonnyWave;

// One owner at a time. A moving control, a drawer and an open menu can
// overlap visually; only the owner may change the card's hover intent.
internal enum InteractionPhase
{
    Idle, Revealing, Card, Withdrawing, Control, Grip, Dragging, Settling, Relocating,
    Drawer, Menu, Inactive
}

internal readonly record struct InteractionState(InteractionPhase Phase)
{
    internal bool AcceptsPress => Phase is not (InteractionPhase.Inactive or InteractionPhase.Menu);
    internal bool SampleHover => Phase is InteractionPhase.Idle or InteractionPhase.Revealing
        or InteractionPhase.Card or InteractionPhase.Withdrawing;
    internal bool HoldingCard(bool open) => Phase == InteractionPhase.Control || Phase == InteractionPhase.Menu && open;
    internal bool OwnsWindow => Phase is InteractionPhase.Grip or InteractionPhase.Dragging or InteractionPhase.Settling;
}

internal sealed partial class Widget
{
    long gestureRevision;
    internal InteractionState Interaction
    {
        get
        {
            if (closed || concealed || suspended || sessionLocked || restoringSnapshot) return new(InteractionPhase.Inactive);
            if (activeMenu != null) return new(InteractionPhase.Menu);
            if (drag != null) return new(!drag.Held ? InteractionPhase.Settling
                : drag.Moving ? InteractionPhase.Dragging : InteractionPhase.Grip);
            if (F.Dock.Relocating) return new(InteractionPhase.Relocating);
            if (Drawer.Open || Drawer.Amount > 0) return new(InteractionPhase.Drawer);
            if (F.Down >= 0 || F.IsMouseCaptured) return new(InteractionPhase.Control);
            if (F.Dock.Open) return new(F.Dock.Amount < 1 ? InteractionPhase.Revealing : InteractionPhase.Card);
            return new(F.Dock.Amount > 0 ? InteractionPhase.Withdrawing : InteractionPhase.Idle);
        }
    }

    // A release observed during rendering is posted to the dispatcher to avoid
    // displaying a modal dialog mid-frame. Ignore it after any newer gesture.
    internal Action PendingDoubleClick(int key)
    {
        var revision = gestureRevision;
        var layout = F.Layout;
        return () =>
        {
            if (gestureRevision != revision || F.Layout != layout || !Interaction.AcceptsPress ||
                F.Down >= 0 || drag != null || Drawer.Open || F.Dock.Relocating) return;
            ++gestureRevision;
            PerformDoubleClick(key);
        };
    }

    void DropHover()
    {
        F.Hover = Drawer.Hover = UiKey.Outside;
        if (Drawer.HoverControl != null) { Drawer.HoverControl = null; Drawer.Revision++; }
        F.Cursor = System.Windows.Input.Cursors.Arrow;
    }
}
