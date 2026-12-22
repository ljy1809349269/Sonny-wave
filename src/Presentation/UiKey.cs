namespace SonnyWave;

// Stable action codes are shared with keyboard, accessibility and release
// checks. A row always has a primary action and an optional trailing action.
internal static class UiKey
{
    internal const int Outside = -1, Previous = 0, Play = 1, Next = 2, Seek = 3, Disc = 4,
        Library = 5, Speaker = 6, Gain = 7, Surface = 9, Collapse = 10, Back = 11, Import = 12,
        MatchFolder = 13, Local = 14, Liked = 15, Recent = 16, Remove = 17, Update = 18,
        Search = 19, PlayAll = 20, Scroll = 21, Filter = 22, Account = 23, Added = 24,
        Settings = 25, Queue = 26, Locate = 27, Sort = 28, Clear = 29, Shuffle = 30,
        Repeat = 31, Platform = 32, QQAccount = 33, Daily = 34, PlayDaily = 35,
        Suggestions = 36, Refresh = 37, SavePick = 38, FirstRow = 100;
    internal static int Row(int index) => FirstRow + index * 2;
    internal static int Extra(int index) => Row(index) + 1;
    internal static int Index(int key) => (key - FirstRow) / 2;
    internal static bool IsExtra(int key) => key >= FirstRow && (key & 1) != 0;
}

internal readonly record struct HitRegion(int Key, Rect Box, double Radius = 0)
{
    internal Point Center => new(Box.X + Box.Width / 2, Box.Y + Box.Height / 2);
    internal static HitRegion Disc(int key, Point center, double r) =>
        new(key, new Rect(center.X - r, center.Y - r, r * 2, r * 2), r);
    internal bool Contains(Point point)
    {
        if (!Box.Contains(point)) return false;
        if (Radius <= 0) return true;
        // A circle's straight section has zero length. Center-relative
        // distances avoid an inverted clamp interval at subpixel positions.
        double r = Min(Radius, Min(Box.Width, Box.Height) / 2);
        var offset = point - Center;
        double x = Max(0, Abs(offset.X) - (Box.Width / 2 - r));
        double y = Max(0, Abs(offset.Y) - (Box.Height / 2 - r));
        return x * x + y * y <= r * r;
    }
}
