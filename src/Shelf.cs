namespace SonnyWave;

// Layout and hit testing share the same coordinates, including the animated clip.
internal sealed class Shelf : LibraryViewModel
{
    public bool Open;
    internal ShelfControl? HoverControl, PressedControl;
    internal ShelfControl? ControlAt(int key, Point design, bool linked)
    {
        if (key < UiKey.Collapse || key >= UiKey.FirstRow || key == UiKey.Scroll || Amount <= 0) return null;
        var p = Map(design);
        if (!Contains(p)) return null;
        var local = new Point(p.X, p.Y - Top - Slide);
        foreach (var slot in Layout(linked).Controls)
            if (slot.Key == key && slot.Enabled && slot.Region.Contains(local)) return slot;
        return null;
    }
    internal string Feedback = "";
    internal bool ReadOnly;
    internal string Message => Feedback.Length > 0 ? Feedback : Status.Length > 0 ? Status :
        ReadOnly ? "只读模式 · 可播放，无法保存更改" : "";
    internal bool ShowClear => IsQueue && (Count > 0 || WaitingForRights);
    public double Amount, Offset;
    internal VinylPanel? Dock;
    internal VinylPanel? Frame => Dock?.At(Amount);
    double fitScale = 1;
    public double Scale { get => Frame?.Scale ?? fitScale; set => fitScale = value; }
    const double DrawerTop = 281;
    public double ShiftX => Frame is { } p ? p.Box.X - ShelfLayout.Left * p.Scale : (1 - Scale) * 285;
    public double ShiftY => Frame?.Box.Y ?? (Offset > 0 ? 0 : DrawerTop * (1 - Scale));
    public Point Map(Point p) => new((p.X - ShiftX) / Scale, (p.Y - ShiftY) / Scale);
    public void Fit(double above, double below)
    {
        Dock = null;
        bool up = below < Extra && above > below;
        Scale = Clamp((up ? above : below) / Extra, .04, 1);
        Offset = up ? Scale * Extra : 0;
        Revision++;
    }
    // If the player sits near the middle of a short screen, a conventional
    // drawer could be only a few pixels high. Let the glass cover part of the
    // player instead. The record and its saved origin never move.
    internal double FitForPlayer(double above, double below, double zoom, double playerWidth, double playerHeight)
    {
        Fit(above, below);
        double total = Max(1, above + playerHeight + below);
        double margin = Min(14, total / 12);
        double available = Min((total - 2 * margin) / Height, (playerWidth - 2 * margin) / ShelfLayout.Width);
        double minimum = Min(1, Min(.80 / zoom, available));
        if (Scale >= minimum) return playerHeight + Extra * Scale;
        double size = minimum * Height;
        bool up = above > below;
        double y = up ? -above + margin : playerHeight + below - margin - size;
        double width = ShelfLayout.Width * minimum;
        Dock = new VinylPanel(up ? VinylSide.Up : VinylSide.Down,
            new Rect((playerWidth - width) / 2, y, width, size), minimum);
        Offset = Max(0, margin - y);
        return Offset + Max(playerHeight, y + size + margin);
    }
    public const double Height = 446, Extra = Height + 14, Footer = Height - 34;
    public double Top => Dock != null ? 0 : Offset > 0 ? -Height : DrawerTop;
    public double Start => Home ? 153 : 119;
    public double Slide => Dock != null ? 0 : (1 - Amount) * (Offset == 0 ? -18 : 18);
    public Rect Clip => Dock != null ? new(ShelfLayout.Left, 0, ShelfLayout.Width, Height) : new(ShelfLayout.Left, Top + (Offset > 0 ? Height * (1 - Amount) : 0), ShelfLayout.Width, Height * Amount);
    double velocity;
    internal void Settle()
    {
        Amount = Open ? 1 : 0; velocity = 0; Scroll = Target = Clamp(Target, 0, Limit);
    }
    public bool Step(double dt, bool folding = false)
    {
        double goal = Open && !folding ? 1 : 0;
        // Exact critically damped spring, reversible even midway through a frame.
        double k = folding ? 55 : Dock != null ? (Open ? 34 : 41) : (Open ? 18 : 23);
        double x = Amount - goal, v = velocity + k * x, decay = Exp(-k * dt);
        Amount = Clamp(goal + (x + v * dt) * decay, 0, 1);
        velocity = (velocity - k * v * dt) * decay;
        if (folding && Amount < .018 || Abs(goal - Amount) < .001 && Abs(velocity) < .025) { Amount = goal; velocity = 0; }
        Target = Clamp(Target, 0, Limit);
        Scroll += (Target - Scroll) * (1 - Exp(-dt / .074));
        if (Abs(Target - Scroll) < .15) Scroll = Target;
        return Amount != goal || Scroll != Target;
    }
    public bool Contains(Point p) => Amount > 0 && Clip.Contains(p) &&
        new HitRegion(UiKey.Surface, new Rect(ShelfLayout.Left, Top + Slide, ShelfLayout.Width, Height), 30).Contains(p);
    readonly ShelfLayout layout = new();
    internal ShelfLayout Layout(bool linked)
    {
        layout.Update(this, linked);
        return layout;
    }
    public int Hit(Point p, bool linked = false) => Contains(p)
        ? Layout(linked).Hit(this, new Point(p.X, p.Y - Top - Slide)) : UiKey.Outside;
}

internal sealed partial class Face
{
    internal readonly Shelf Shelf = new();
    internal Point LibraryButton => VinylMode ? new(308, 166) : new(523 - 36 * M, 82);
    void DrawLibraryButton(DrawingContext dc)
    {
        var p = LibraryButton;
        dc.PushTransform(new TranslateTransform(p.X, p.Y));
        if (Down == UiKey.Library) dc.PushTransform(new ScaleTransform(.88, .88));
        if (Shelf.Open || Heat[UiKey.Library] > 0) dc.DrawEllipse(B(0xffffff, Shelf.Open ? 78 : (int)(78 * Heat[UiKey.Library])), null, new Point(), 17, 17);
        var ink = Shelf.Open ? B(tinted ? accent : 0xff792e) : Mix(0x40556c, 0xd8e6f6);
        for (int i = -1; i < 2; i++)
        {
            dc.DrawEllipse(ink, null, new Point(-9, i * 6), 1.6, 1.6);
            dc.DrawRoundedRectangle(ink, null, new Rect(-4, i * 6 - 1.1, 14, 2.2), 1, 1);
        }
        if (Down == UiKey.Library) dc.Pop();
        dc.Pop();
    }
    DrawingGroup? content;
    (int Revision, int Layout, int Hover, int Press, double Position, double Theme, bool Busy, bool Confirm, string Message,
        int Index, string? Selected, int SourceRow, bool Playing, bool Loading, bool Linked) previous;
    void DrawShelf(DrawingContext dc, bool background = true)
    {
        var s = Shelf;
        if (s.Amount <= 0) { content = null; return; }
        dc.PushTransform(new TranslateTransform(s.ShiftX, s.ShiftY));
        dc.PushTransform(new ScaleTransform(s.Scale, s.Scale));
        dc.PushOpacity(ListLayerOpacity);
        var visible = s.Clip;
        visible.Inflate(15, 15 * s.Amount);
        dc.PushClip(new RectangleGeometry(visible, 29, 29));
        dc.PushTransform(new TranslateTransform(0, s.Top + s.Slide));
        var surface = new Rect(ShelfLayout.Left + 1, 1, ShelfLayout.Width - 2, Shelf.Height - 2);
        if (s.Dock != null && !VinylMode) dc.DrawRoundedRectangle(Mix(0xe5f2ff, 0x1c324a, 86), null, surface, 29, 29);
        if (background) Glass(dc, surface, 29, s.Top + s.Slide, s.Frame, s.Dock != null ? ShelfLayout.Left : 0);
        // The expensive text and glyphs stay unchanged through an open/close animation.
        var layout = s.Layout(Player.Linked);
        var now = (s.Revision, layout.Version, s.Hover, Down, s.Scroll, D, s.Busy, s.Confirm, s.Message, Player.Index,
            Player.SelectionKey, Player.Position.SourceIndex, Player.Playing, Player.Busy, Player.Linked);
        if (content == null || previous != now)
        {
            previous = now;
            content = new DrawingGroup();
            using (var body = content.Open()) DrawRows(body, layout);
            content.Freeze();
        }
        double inkFade = InkFade;
        if (inkFade < 1) dc.PushOpacity(inkFade);
        dc.DrawDrawing(content);
        if (inkFade < 1) dc.Pop();
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }
    void DrawRows(DrawingContext dc, ShelfLayout layout)
    {
        var s = Shelf;
        if (s.Amount <= 0) return;
        var ink = Mix(0x16273d, 0xf6faff);
        var muted = Mix(0x495e77, 0xc1d4e8);
        var accent = Mix(0xb84614, 0xffac73);
        var milk = B(0xffffff, (int)(103 - 79 * D));
        var focus = B(0xffffff, (int)(184 - 136 * D));
        var selected = Mix(0xffe7d5, 0x674633, 221);
        var pressed = Mix(0xffceb0, 0x815035, 235);
        bool Hot(int key) => s.Hover == key;
        Brush Surface(int id, bool active = false) =>
            Down == id ? pressed : Hot(id) ? focus : active ? selected : milk;
        void Icon(double x, double y, string symbol, Brush bg, Brush fg)
        {
            dc.DrawRoundedRectangle(bg, null, new Rect(x, y, 43, 43), 14, 14);
            Text(dc, symbol, x + 11, y + 5, 21, fg, 30, true);
        }
        DrawShelfControls(dc, layout, ink, muted, accent, milk, focus, selected, pressed);
        dc.PushClip(new RectangleGeometry(ShelfLayout.Viewport(s)));
        if (s.Count == 0)
        {
            Text(dc, s.EmptyMessage, 64, s.Start + 62, 20, ink, 446, true);
            if (s.Home) Text(dc, "点击「导入歌单」，粘贴歌单或 QQ 音乐专辑链接", 64, s.Start + 102, 16, muted, 462);
        }
        double pitch = s.RowHeight;
        int first = (int)(s.Scroll / pitch);
        for (int i = first; i < Min(s.Count, first + LibraryViewModel.VisibleRows + 1); i++)
        {
            var row = ShelfLayout.Row(s, i);
            double y = row.Top;
            int key = UiKey.Row(i);
            var mix = s.Catalog ? s.CatalogItems[i] : null;
            var track = s.Catalog ? null : s.Tracks[i];
            bool toggle = track != null && s.CanToggle(i, Player.Position);
            bool current = toggle || (!s.IsQueue && track != null && Player.IsCurrent(track) &&
                (s.List == null || s.PlayingList != LibraryViewModel.Key(s.List) || Player.Position.Count != s.Count));
            if (s.KeyboardRow == i) dc.DrawRoundedRectangle(Surface(key, true), new Pen(accent, 1.5), new Rect(36, y + 2, 494, pitch - 4), 16, 16);
            else if (Hot(key) || Hot(key + 1) || current || Down == key || Down == key + 1)
                dc.DrawRoundedRectangle(Down == key || Down == key + 1 ? pressed : Hot(key) || Hot(key + 1) ? focus : selected, null, new Rect(36, y + 2, 494, pitch - 4), 16, 16);
            if (mix != null)
            {
                bool qq = mix.Service == PlaylistLinks.QQ;
                y += (row.Height - LibraryViewModel.Row) / 2;
                if (s.Covers.TryGetValue(LibraryViewModel.Key(mix), out var thumbnail))
                {
                    var card = new Rect(48, y + 6, 43, 43);
                    dc.PushClip(new RectangleGeometry(card, 12, 12));
                    dc.DrawImage(thumbnail, card); dc.Pop();
                }
                else Icon(48, y + 6, "♫", qq ? B(0x21876e) : B(0xe15e4c), Brushes.White);
                Text(dc, mix.Name, 106, y + 2, 18, ink, 351, true);
                string updated = mix.Updated is > 0 and < 253402300799 ?
                    $"   ·   {DateTimeOffset.FromUnixTimeSeconds(mix.Updated).LocalDateTime:MM/dd HH:mm} 更新" : "";
                string caption = s.Picks ? mix.Total > 0 ? $"网易云音乐   ·   {mix.Total} 首" : "网易云音乐   ·   为你推荐" :
                    $"{mix.SourceLabel}   ·   {mix.CountText}{updated}";
                if (s.LoadingPick == key || s.LoadingPick == key + 1) caption = "正在读取歌单…";
                Text(dc, caption, 106, y + 29, 15, muted, 353);
                bool active = s.PlayingList == LibraryViewModel.Key(mix) && !Player.Linked;
                var at = new Point(ShelfLayout.ActionX, y + 28);
                dc.DrawEllipse(Surface(key + 1, active), null, at, 18, 18);
                RowTransport(dc, at, active || Hot(key + 1) ? accent : ink,
                    active && Player.Busy || s.LoadingPick == key + 1, active && Player.Playing);
            }
            else if (track != null)
            {
                Text(dc, (i + 1).ToString("00"), 50, y + 17, 16, current ? accent : muted, 49, true);
                Text(dc, track.Title, 106, y + 2, 18, current ? accent : ink, track.HasSource ? 304 : 344, true);
                string meta = string.Join("  ·  ", new[] { track.Artist, track.Album }.Where(t => t.Length > 0));
                if (s.Tab == 2 && s.Access.Hearts.For(track) && !s.Liked(track))
                    meta = "本机收藏  ·  " + meta;
                if (!s.Access.Allowed(track) && track.Cloud)
                    meta = (s.Access.SignedIn ? "当前账号不可播" : "登录后核对权限") + (meta.Length == 0 ? "" : "  ·  " + meta);
                Text(dc, meta.Length > 0 ? meta : "本地音乐", 106, y + 29, 15, muted, 303);
                if (track.HasSource)
                {
                    bool liked = s.Liked(track), pending = s.HeartBusy(track);
                    if (s.ReadOnly) dc.PushOpacity(.40);
                    if (Hot(key + 1)) dc.DrawEllipse(milk, null, new Point(ShelfLayout.HeartX, y + 28), 18, 18);
                    if (pending || s.Access.Hearts.For(track) && !s.Access.Hearts.Loaded)
                    {
                        for (int dot = -1; dot <= 1; dot++)
                            dc.DrawEllipse(pending ? accent : muted, null, new Point(ShelfLayout.HeartX + dot * 6, y + 28), 1.8, 1.8);
                    }
                    else Text(dc, liked ? "♥" : "♡", ShelfLayout.HeartX - 8, y + 11, 23, liked || Hot(key + 1) ? B(0xf56b49) : muted, 35);
                    if (s.ReadOnly) dc.Pop();
                    if (!s.Access.Allowed(track)) { Text(dc, s.Access.SignedIn ? "受限" : "登录", 478, y + 19, 15, muted, 44); continue; }
                    var at = new Point(ShelfLayout.ActionX, y + 28);
                    dc.DrawEllipse(Surface(key, current), null, at, 16, 16);
                    RowTransport(dc, at, current || Hot(key) || track.Cloud && track.Online == false && track.File == null ? accent : ink,
                        toggle && Player.Busy, toggle && Player.Playing);
                }
                else Text(dc, s.Recommended ? "刷新" : s.List != null ? "更新" : "缺少来源", 449, y + 15, 15, muted, 77);
            }
        }
        dc.Pop();
        if (s.Limit > 0)
        {
            var thumb = ShelfLayout.Thumb(s);
            if (Down == UiKey.Scroll || s.Hover == UiKey.Scroll) thumb.Inflate(1, 0);
            dc.DrawRoundedRectangle(Down == UiKey.Scroll ? accent : Mix(0x627990, 0xd5e6ff, 151), null, thumb, 2, 2);
        }
    }
}
