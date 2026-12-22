namespace SonnyWave;

internal enum ShelfPart { Back, Collapse, Pill, Search, Daily, Listen, Suggestions, Tab, Footer }
internal readonly record struct ShelfControl(ShelfPart Part, HitRegion Region, bool Enabled = true)
{
    internal int Key => Region.Key;
    internal Rect Box => Region.Box;
    internal Point Center => Region.Center;
}

// Generated only when the selection or the set of available actions changes.
// The renderer and the pointer router consume the same ordered collection.
// Spaces between adjacent controls are content, never an implicit shortcut.
internal sealed class ShelfLayout
{
    internal const double Left = 19, Width = 532, Inner = Left + 20, Right = Left + Width - 20;
    internal const double HeaderY = 34, ToolbarY = 76, BarHeight = 36, Gap = 10;
    internal const double FooterY = Shelf.Footer - 7;
    internal const double RowLeft = 34, RowRight = 525, HeartX = 441, ActionX = 495;
    internal const double ThumbX = Right + 4, ThumbWidth = 3;
    internal readonly List<ShelfControl> Controls = new(15);
    readonly record struct State(int Tab, string? Service, bool Linked, bool Empty, bool Waiting,
        bool Account, bool Filter, bool Notice, bool Busy, bool ReadOnly, bool Saved);
    State? previous;
    internal int Version { get; private set; }
    internal double TitleEnd { get; private set; }
    internal bool Update(Shelf s, bool linked)
    {
        var state = new State(s.Tab, s.List?.Service, linked, s.Count == 0, s.WaitingForRights, s.Access.SignedIn,
            s.Filter.Length > 0, s.Message != "", s.Busy, s.ReadOnly, s.ReadOnly && s.StoredPick != null);
        if (previous == state) return false;
        previous = state;
        Version++;
        Controls.Clear();
        void Add(int key, double x, double y, double width, double height, ShelfPart part, bool enabled = true) =>
            Controls.Add(new(part, new HitRegion(key, new Rect(x, y, width, height)), enabled &&
                (!state.ReadOnly || key is not (UiKey.Import or UiKey.Update or UiKey.Remove or UiKey.MatchFolder)
                    && (key != UiKey.SavePick || state.Saved))));
        void Pill(int key, double x, double width, bool enabled = true) =>
            Add(key, x, ToolbarY, width, BarHeight, ShelfPart.Pill, enabled);
        void Foot(int key, double x, double end) =>
            Add(key, x, FooterY, end - x, 32, ShelfPart.Footer);
        void Header(int key, double x, double width, bool enabled = true)
        {
            Add(key, x, s.Home ? HeaderY - BarHeight / 2 : 10, width, BarHeight, ShelfPart.Pill, enabled);
            TitleEnd = Min(TitleEnd, x - Gap);
        }
        double fold = Right - 17;
        TitleEnd = fold - 28;
        if (!s.Home) Controls.Add(new(ShelfPart.Back, HitRegion.Disc(UiKey.Back, new(Inner + 17, HeaderY), 19)));
        Controls.Add(new(ShelfPart.Collapse, HitRegion.Disc(UiKey.Collapse, new(fold, HeaderY), 19)));
        if (s.Home || s.Net || s.Picks) Header(UiKey.Account, s.Home ? 207 : 237, 129);
        else if (s.Tab == 2 && state.Account) Header(UiKey.Refresh, 237, 129);
        if (s.Home) Header(UiKey.Import, 356, 128, !s.Busy);
        else if (s.Recommended) Header(UiKey.Refresh, 373, 112);
        else if (s.ShowClear) Header(UiKey.Clear, 373, 112);
        else if (state.Service == MusicServices.QQ) Header(UiKey.QQAccount, 373, 112);
        else if (!s.IsQueue) Header(UiKey.MatchFolder, 373, 112, !s.Busy);

        if (s.Home)
        {
            double width = (Right - Inner - Gap) / 2;
            Add(UiKey.Daily, Inner, 61, width, 42, ShelfPart.Daily);
            Add(UiKey.PlayDaily, Inner + width - 54, 61, 54, 42, ShelfPart.Listen);
            Add(UiKey.Suggestions, Right - width, 61, width, 42, ShelfPart.Suggestions);
            const int tabs = UiKey.Recent - UiKey.Local + 1;
            double pitch = (Right - Inner) / tabs;
            for (int i = 0; i < tabs; i++) Add(UiKey.Local + i, Inner + i * pitch, 110, pitch - Gap + 1, 33, ShelfPart.Tab);
        }
        else if (s.IsQueue)
        {
            Pill(UiKey.Shuffle, 44, 150);
            if (!linked) Pill(UiKey.Repeat, 210, 150);
            Pill(!state.Empty ? UiKey.Locate : state.Waiting ? UiKey.Account : UiKey.Back, 400, 124);
        }
        else if (!s.Catalog)
        {
            Pill(UiKey.PlayAll, 44, 108, !state.Empty);
            Add(UiKey.Search, 162, ToolbarY, 195, BarHeight, ShelfPart.Search);
            Pill(UiKey.Locate, 366, 75);
            Pill(UiKey.Sort, 450, 74);
        }

        if (s.Recommended)
        {
            if (s.Picks) Foot(UiKey.Back, Inner, 187);
            else
            {
                Foot(UiKey.Filter, Inner, 200);
                if (s.Tab == 5) Foot(UiKey.SavePick, 215, 389);
            }
            Foot(UiKey.Queue, 398, Right);
        }
        else if (s.Home)
        {
            if (!state.Notice && !state.Busy) Foot(UiKey.Import, Inner, 267);
            Foot(UiKey.Queue, 295, 423);
            Foot(UiKey.Settings, 431, Right);
        }
        else if (!s.IsQueue)
        {
            if (state.Service == MusicServices.QQ && !state.Filter)
            {
                Add(UiKey.MatchFolder, Inner, FooterY, 162 - Inner, 32, ShelfPart.Footer, !state.Busy);
                Foot(UiKey.Platform, 173, 326);
            }
            else if (s.Net || state.Filter)
            {
                Foot(UiKey.Filter, Inner, 179);
                if (s.Net && state.Account) Foot(UiKey.Added, 190, 326);
            }
            if (s.List != null)
            {
                Foot(UiKey.Update, 336, 437);
                Foot(UiKey.Remove, 446, Right);
            }
        }
        return true;
    }

    internal static Rect Viewport(Shelf s) => new(RowLeft, s.Start, Right - RowLeft + 3, s.View);
    internal static Rect Row(Shelf s, int index) => new(RowLeft, s.Start + index * s.RowHeight - s.Scroll, RowRight - RowLeft, s.RowHeight);
    internal static Rect Thumb(Shelf s)
    {
        double height = Max(20, s.View * s.View / (s.View + s.Limit));
        var pos = s.Limit > 0 ? Clamp(s.Scroll / s.Limit, 0, 1) : 0;
        return new(ThumbX, s.Start + (s.View - height) * pos, ThumbWidth, height);
    }

    internal int Hit(Shelf s, Point point)
    {
        for (int i = Controls.Count - 1; i >= 0; i--)
        {
            var slot = Controls[i];
            if (!slot.Region.Contains(point)) continue;
            return slot.Enabled ? slot.Key : UiKey.Surface;
        }
        if (point.Y >= s.Start && point.Y < s.Start + s.View)
        {
            if (s.Limit > 0 && point.X is >= RowRight and <= ThumbX + ThumbWidth + 5) return UiKey.Scroll;
            int index = (int)((point.Y - s.Start + s.Scroll) / s.RowHeight);
            if ((uint)index < s.Count && Row(s, index).Contains(point))
            {
                bool extra = s.Catalog ? point.X >= ActionX - 32 :
                    point.X is >= HeartX - 26 and < HeartX + 30 && s.Tracks[index].HasSource;
                if (extra && !s.Catalog && s.ReadOnly) return UiKey.Surface;
                return extra ? UiKey.Extra(index) : UiKey.Row(index);
            }
        }
        return UiKey.Surface;
    }
}
