using System.Windows.Input;

namespace SonnyWave;

internal sealed partial class Face
{
    internal Point DesignPoint(Point local)
    {
        var scale = CanvasScale > 0 ? CanvasScale : 1;
        return new Point(local.X / scale + Dock.Bounds.X, local.Y / scale + Dock.Bounds.Y - Shelf.Offset);
    }

    // WPF's default hit test walks the cached DrawingGroup, including the scrolling
    // rows' clip. It can miss the header, controls and empty space of the glass.
    // Use the same panel and disc geometry for the HwndSource and WPF event routing.
    internal bool ContainsSurface(Point local)
    {
        return ContainsDesignSurface(DesignPoint(local));
    }

    internal bool ContainsDesignSurface(Point p)
    {
        if ((Layout == PlayerLayout.Full || VinylMode) && OverList(p)) return true;
        if (DrawerReplacesPlayer) return false;
        if (VinylMode && InCard(p)) return true;
        if (Target(UiKey.Disc).Contains(p)) return true;
        if (Panel.IsEmpty) return false;
        var radius = Layout == PlayerLayout.Mini ? 38 : 22 + 22 * M;
        return new HitRegion(UiKey.Surface, Panel, radius).Contains(p);
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters parameters) =>
        ContainsSurface(parameters.HitPoint) ? new PointHitTestResult(this, parameters.HitPoint) : null;
}

internal sealed partial class Widget
{
    Point Local(MouseEventArgs e) => F.DesignPoint(e.GetPosition(F));
    internal int Hit(Point p)
    {
        if (F.Layout == PlayerLayout.Full || F.VinylMode)
        {
            if (F.OverList(p))
            {
                if (Drawer.Dock != null && !F.ListInteractive) return UiKey.Surface;
                int shelfHit = Drawer.Hit(Drawer.Map(p), P.Linked);
                return shelfHit == UiKey.Outside ? UiKey.Surface : shelfHit;
            }
        }
        if (F.DrawerReplacesPlayer) return UiKey.Outside;
        int action = F.VinylMode ? F.HitCard(p) : F.HitPlayer(p);
        if (action != UiKey.Outside) return action;
        return F.Target(UiKey.Disc).Contains(p) ? UiKey.Disc : UiKey.Outside;
    }
    internal bool DragHandle(int key, Point p)
    {
        if (key == UiKey.Disc) return true;
        if (key == UiKey.Outside) return !F.VinylMode && F.ContainsDesignSurface(p);
        if (key != UiKey.Surface) return false;
        if (F.OverList(p))
        {
            if (!Drawer.Open || !F.ListInteractive) return false;
            var local = Drawer.Map(p);
            local.Y -= Drawer.Top + Drawer.Slide;
            // Only the heading, never a disabled toolbar button or a song.
            var start = Drawer.Home ? ShelfLayout.Inner : ShelfLayout.Inner + 44;
            return local.X >= start && local.X < Drawer.Layout(P.Linked).TitleEnd &&
                local.Y >= 10 && local.Y < 56;
        }
        if (!F.VinylMode || !F.InCard(p) || Drawer.Open || F.Dock.Relocating ||
            F.Dock.WithdrawalStart > 0 || F.SongLayerOpacity < .8 || !F.Part(UiKey.Outside).Ready) return false;
        var text = F.CardPoint(p, UiKey.Outside);
        return text.X is >= 16 and <= 332 && text.Y is >= 10 and <= 82;
    }

    internal bool ExpandOnDoubleClick(int key) => F.Layout != PlayerLayout.Full &&
        (key == UiKey.Disc || !F.VinylMode && key == UiKey.Outside);
    double GainAt(Point p) => Clamp((F.CardPoint(p, UiKey.Gain).X - F.GainStart) / (F.GainEnd - F.GainStart), 0, 1);
    double Fraction(Point p) => Clamp((F.CardPoint(p, UiKey.Seek).X - F.ProgressStart) / (F.ProgressEnd - F.ProgressStart), 0, 1);
    double thumbGrab;
    void ScrollThumb(Point p, bool begin = false)
    {
        var s = Drawer;
        var thumb = ShelfLayout.Thumb(s);
        if (s.Limit <= 0 || s.View <= thumb.Height) return;
        double y = s.Map(p).Y - s.Top - s.Slide;
        if (begin)
        {
            bool onGrip = y >= thumb.Top && y <= thumb.Bottom;
            thumbGrab = onGrip ? y - thumb.Top : thumb.Height / 2;
            s.Target = s.Scroll;
            if (onGrip) return;
        }
        double fraction = (y - s.Start - thumbGrab) / (s.View - thumb.Height);
        s.Scroll = s.Target = Clamp(fraction, 0, 1) * s.Limit;
        Wake();
    }
    void MoveOver(object sender, MouseEventArgs e)
    {
        // A released move closes the gesture without using its coordinates.
        if (drag is { Held: true })
        {
            if (e.LeftButton == MouseButtonState.Released) EndPointerDrag();
            else SamplePointer(fromInput: true);
            return;
        }
        if (e.LeftButton == MouseButtonState.Released && F.Down != UiKey.Outside)
        {
            // Let an already queued button-up finish its action. A missing
            // up must never make a slider keep following the pointer.
            if (!F.IsMouseCaptured) CancelPress();
            else
            {
                var revision = gestureRevision;
                Dispatcher.InvokeAsync(() =>
                {
                    if (revision == gestureRevision && F.Down >= 0 && Mouse.LeftButton == MouseButtonState.Released)
                        CancelPress();
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            return;
        }
        var p = Local(e); if (F.Down == UiKey.Scroll) { ScrollThumb(p); return; }
        if (F.Down == UiKey.Gain) { ChangeLevel(GainAt(p)); return; }
        if (F.Down == UiKey.Seek) { F.Seeking = Fraction(p); Wake(); }
        UpdateHover(p);
    }
    internal void UpdateHover(Point p)
    {
        int hit = Hit(p);
        if (hit == UiKey.Speaker && CurrentLevel != null) F.VolumeLife = 2.8;
        var slot = Drawer.ControlAt(hit, p, P.Linked);
        bool changed = Drawer.HoverControl != slot || hit != F.Hover || hit != Drawer.Hover;
        if (Drawer.HoverControl != slot) { Drawer.HoverControl = slot; Drawer.Revision++; }
        if (!changed && hit != UiKey.Surface) return;
        if (hit != F.Hover && ((uint)hit < F.Heat.Length || (uint)F.Hover < F.Heat.Length))
            Frames.Feedback = true;
        F.Hover = Drawer.Hover = hit;
        var cursor = hit switch
        {
            UiKey.Seek or UiKey.Gain => Cursors.ScrollWE,
            UiKey.Scroll => Cursors.ScrollNS,
            UiKey.Surface => !S.LockPosition && DragHandle(hit, p) ? Cursors.SizeAll : Cursors.Arrow,
            UiKey.Outside or UiKey.Disc => S.LockPosition || !DragHandle(hit, p) ? Cursors.Arrow : Cursors.SizeAll,
            _ => Cursors.Hand
        };
        if (F.Cursor != cursor) F.Cursor = cursor;
        if (changed) Wake();
    }

    void PerformDoubleClick(int key)
    {
        if (ExpandOnDoubleClick(key)) { SetLayout(PlayerLayout.Full); preferences?.RefreshChoices(); }
        else if (key == UiKey.Disc) Pick();
    }

    void EndPointerDrag()
    {
        if (ReleaseWindowDrag() is int key) PerformDoubleClick(key);
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        if (!Interaction.AcceptsPress) return;
        if (F.Down != UiKey.Outside || drag != null) CancelPress();
        ++gestureRevision;
        F.Focus(); var point = Local(e); int index = Hit(point);
        if (DragHandle(index, point))
        {
            if (Drawer.CancelConfirmation()) Wake();
            int? action = e.ClickCount == 2 && (ExpandOnDoubleClick(index) || index == UiKey.Disc) ? index : null;
            // Wait until release to distinguish a double click from a rapid re-grab.
            if (S.LockPosition)
            {
                if (action.HasValue) PerformDoubleClick(action.Value);
            }
            else if (e.LeftButton == MouseButtonState.Pressed && DesktopLayer.TryCursorPixels(out var start) && F.CaptureMouse())
                BeginWindowDrag(start, index == UiKey.Surface, action);
            return;
        }
        StartControl(index, point, e.ClickCount);
        if (F.Down >= 0 && !F.CaptureMouse()) CancelPress();
    }

    object? pressedEntry, pressedHeartOwner;
    bool pressedHeartState, pressedHeartPending, pressedHeartLoaded;
    int pressedView;
    object? EntryAt(int key)
    {
        if (key < UiKey.FirstRow) return null;
        var s = Drawer;
        int i = UiKey.Index(key);
        if (i >= s.Count) return null;
        return s.Catalog ? s.CatalogItems[i] : s.Tracks[i];
    }
    internal void StartControl(int index, Point point, int clickCount = 1)
    {
        // Removing a favorite can slide the next row under the pointer.
        // The second click in a double-click must never affect that song.
        if (clickCount > 1 && index >= UiKey.FirstRow && UiKey.IsExtra(index) && !Drawer.Catalog) return;
        if (Drawer.CancelConfirmation(index)) Wake();
        if (index < 0 || index == UiKey.Surface) return;
        if (index is UiKey.Previous or UiKey.Play or UiKey.Next) CancelRecommendations();
        ++gestureRevision;
        F.Down = index;
        Drawer.PressedControl = Drawer.ControlAt(index, point, P.Linked);
        pressedView = Drawer.SelectionVersion;
        pressedEntry = EntryAt(index);
        if (pressedEntry is Song pressed && UiKey.IsExtra(index))
        {
            pressedHeartOwner = P.Access.Hearts.Identity;
            pressedHeartLoaded = P.Access.Hearts.Loaded;
            pressedHeartState = Drawer.Liked(pressed);
            pressedHeartPending = Drawer.HeartBusy(pressed);
        }
        // Stop easing under the pointer before comparing the down/up targets.
        if (index >= UiKey.FirstRow) Drawer.Target = Drawer.Scroll;
        if (index == UiKey.Gain) ChangeLevel(GainAt(point));
        if (index == UiKey.Scroll) ScrollThumb(point, true);
        if (index == UiKey.Seek) F.Seeking = Fraction(point);
        Wake();
    }
    internal void CancelPress()
    {
        ++gestureRevision;
        if (drag != null) CommitWindowDrag();
        F.Down = UiKey.Outside; F.Seeking = null; pressedEntry = null; pressedHeartOwner = null; Drawer.PressedControl = null;
        if (F.IsMouseCaptured) F.ReleaseMouseCapture();
        Wake();
    }
    async void Lift(object sender, MouseButtonEventArgs e)
    {
        if (drag is { Held: true }) { EndPointerDrag(); return; }
        await FinishControl(Local(e));
    }
    internal async Task FinishControl(Point p)
    {
        int down = F.Down;
        if (down < 0) return;
        var entry = pressedEntry;
        if (entry is Song pressed && UiKey.IsExtra(down) &&
            (pressedHeartOwner != P.Access.Hearts.Identity || pressedHeartState != Drawer.Liked(pressed) || pressedHeartPending ||
             P.Access.Hearts.For(pressed) && pressedHeartLoaded != P.Access.Hearts.Loaded))
        {
            CancelPress();
            Hint(pressedHeartPending ? "正在同步这首歌的红心" : "收藏状态已更新，请重新选择");
            return;
        }
        if (down >= UiKey.Collapse && (pressedView != Drawer.SelectionVersion ||
            Drawer.PressedControl != Drawer.ControlAt(down, p, P.Linked)))
        {
            CancelPress();
            return;
        }
        if (down == UiKey.Scroll) ScrollThumb(p);
        CancelPress();
        if (down >= UiKey.FirstRow)
        {
            Drawer.Target = Clamp(Round(Drawer.Scroll / Drawer.RowHeight) * Drawer.RowHeight, 0, Drawer.Limit);
            if (entry == null || !Equals(entry, EntryAt(down))) { Hint("列表已更新，请重新选择"); return; }
        }
        F.NoticeLife = 0; Wake();
        if (down == UiKey.Gain) ChangeLevel(GainAt(p));
        else if (down == UiKey.Scroll) Drawer.Target = Round(Drawer.Target / Drawer.RowHeight) * Drawer.RowHeight;
        else if (down == UiKey.Seek)
        {
            if (!P.Linked && P.Duration <= 0) Hint(P.Busy ? "加载完成后可以拖动进度" : "播放歌曲后可以拖动进度");
            else await P.Seek(Fraction(p));
        }
        else if (down >= 0 && Hit(p) == down)
        {
            if (down == UiKey.Speaker) ChangeLevel(mute: true);
            else if (down == UiKey.Library && F.VinylMode) LibraryShortcut();
            else if (down >= UiKey.Library) await LibraryClick(down);
            else if (down == UiKey.Play) await P.Toggle(); else await P.Skip(down - UiKey.Play);
        }
    }
    void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (drag is { Held: true } || F.Down != UiKey.Outside) return;
        if (Drawer.CancelConfirmation()) Wake();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Zoom(S.Zoom * Pow(1.08, e.Delta / 120.0));
            preferences?.RefreshChoices();
        }
        else if (Drawer.Contains(Drawer.Map(Local(e))))
        {
            double steps = Sign(e.Delta) * Max(1, Round(Abs(e.Delta) / 60d));
            Drawer.Target = Clamp((Round(Drawer.Target / Drawer.RowHeight) - steps) * Drawer.RowHeight, 0, Drawer.Limit);
            Drawer.Hover = -1; Wake();
        }
        else ChangeLevel((CurrentLevel?.Value ?? 0) + Sign(e.Delta) * .04);
    }
    async void Hotkey(object sender, KeyEventArgs e)
    {
        if (Drawer.Open && await LibraryKeys(e.Key, Keyboard.Modifiers, e.IsRepeat)) { e.Handled = true; return; }
        if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        { ShowMenu(keyboard: true); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma) { e.Handled = true; ShowPreferences(); return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V) { e.Handled = true; ShowImport(paste: true); return; }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.Space or Key.Left or Key.Right) CancelRecommendations();
        switch (e.Key)
        {
            case Key.Up: ChangeLevel((CurrentLevel?.Value ?? 0) + .04); break;
            case Key.Down: ChangeLevel((CurrentLevel?.Value ?? 0) - .04); break;
            case Key.Space: await P.Toggle(); break;
            case Key.Left: await P.Skip(-1); break;
            case Key.Right: await P.Skip(1); break;
            case Key.M: if (!e.IsRepeat) { Switch(); preferences?.RefreshChoices(); } break;
            case Key.B: if (!e.IsRepeat) { SetLayout((PlayerLayout)(((int)S.Layout + 1) % Enum.GetValues<PlayerLayout>().Length)); preferences?.RefreshChoices(); } break;
            case Key.T: if (!e.IsRepeat) { Theme(); preferences?.RefreshChoices(); } break;
            case Key.O: Pick(); break;
            case Key.Q: if (!e.IsRepeat) OpenQueue(); break;
            case Key.F when Drawer.Open && !Drawer.Catalog && !Drawer.IsQueue: SearchTracks(); break;
            case Key.J when Drawer.Open: LocateCurrent(); break;
            case Key.L: if (!e.IsRepeat) LibraryShortcut(); break;
            case Key.Home when Drawer.Open: Drawer.Target = 0; Wake(); break;
            case Key.End when Drawer.Open: Drawer.Target = Drawer.Limit; Wake(); break;
            case Key.PageDown when Drawer.Open: Drawer.Target += Drawer.View; Wake(); break;
            case Key.PageUp when Drawer.Open: Drawer.Target -= Drawer.View; Wake(); break;
            case Key.Escape: if (Drawer.Open) ToggleLibrary(); else Conceal(); break;
            default: return;
        }
        e.Handled = true;
    }
}
