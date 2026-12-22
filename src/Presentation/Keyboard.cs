using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;

namespace SonnyWave;

internal sealed partial class Widget
{
    internal async Task<bool> LibraryKeys(Key key, ModifierKeys modifiers, bool repeat = false)
    {
        var s = Drawer;
        if (s.CancelConfirmation())
        {
            Wake();
            if (key == Key.Escape) return true;
        }
        if (key == Key.F && modifiers == ModifierKeys.Control && !s.Catalog && !s.IsQueue) { SearchTracks(); return true; }
        if (key == Key.Back && !s.Home) { await LibraryClick(UiKey.Back); return true; }
        if (s.Count == 0)
            return modifiers == ModifierKeys.None && key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End;
        int first = Clamp((int)Round(s.Target / s.RowHeight), 0, s.Count - 1);
        int cursor = s.KeyboardRow;
        if (cursor < first || cursor >= first + LibraryViewModel.VisibleRows) cursor = -1;
        int index = cursor < 0 ? first : cursor;
        if (key == Key.Enter && modifiers == ModifierKeys.None) { await LibraryClick(UiKey.Row(index)); return true; }
        if (!s.Catalog && (key == Key.Apps || key == Key.F10 && modifiers == ModifierKeys.Shift)) { s.KeyboardRow = index; SongMenu(index, keyboard: true); return true; }
        if (!s.Catalog && key == Key.H && modifiers == ModifierKeys.Control)
        {
            if (!repeat && s.Tracks[index].HasSource) await LibraryClick(UiKey.Extra(index));
            return true;
        }
        if (s.IsQueue && modifiers == ModifierKeys.Control && key is Key.Up or Key.Down)
        {
            var to = Clamp(index + (key == Key.Up ? -1 : 1), 0, s.Count - 1);
            await EditQueue(index, to);
            index = to;
        }
        else
        {
            if (modifiers != ModifierKeys.None) return false;
            index = key switch
            {
                Key.Up => index - 1,
                Key.Down => cursor < 0 ? first : cursor + 1,
                Key.Home => 0,
                Key.End => s.Count - 1,
                Key.PageDown => index + LibraryViewModel.VisibleRows,
                Key.PageUp => index - LibraryViewModel.VisibleRows,
                _ => -1
            };
            if (index == -1 && key is not (Key.Up or Key.PageUp)) return false;
        }
        index = Clamp(index, 0, s.Count - 1);
        s.KeyboardRow = index;
        if (index < first || index >= first + LibraryViewModel.VisibleRows) s.Locate(index);
        s.Revision++;
        string label = s.Catalog ? s.CatalogItems[index].Name : s.Tracks[index].Title + "  " + s.Tracks[index].Artist;
        F.Announce($"{index + 1} / {s.Count}  {label}");
        Wake();
        return true;
    }
}

internal sealed partial class Face
{
    internal void Announce(string title)
    {
        if (AutomationProperties.GetName(this) == title) return;
        AutomationProperties.SetName(this, title);
        if (UIElementAutomationPeer.FromElement(this) is AutomationPeer peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new AudioPeer(this);

    sealed class AudioPeer(Face source) : FrameworkElementAutomationPeer(source), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetClassNameCore() => "SonnyWavePlayer";
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);
        public void Invoke()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            source.Dispatcher.InvokeAsync(() => source.RequestPlay?.Invoke());
        }
    }
    internal Action? RequestPlay;
}
