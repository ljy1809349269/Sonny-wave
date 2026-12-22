namespace SonnyWave;

internal sealed partial class Face
{
    static readonly string[] tabs = ["本地音乐", "我喜欢的", "最近播放"];

    // Draw only the slots the active layout supplied. Replacing or hiding
    // a control automatically replaces or removes its command and hit box.
    void DrawShelfControls(DrawingContext dc, ShelfLayout layout, Brush ink, Brush muted, Brush accent,
        Brush milk, Brush focus, Brush selected, Brush pressed)
    {
        var s = Shelf;
        bool currentDaily = s.TodayKey != null && s.PlayingList == s.TodayKey && !Player.Linked;
        bool active(int key) => key switch
        {
            UiKey.Clear or UiKey.Remove => s.Confirm,
            UiKey.Shuffle => s.Shuffle && !Player.Linked,
            UiKey.Repeat => s.Repeat && !Player.Linked,
            UiKey.Search => s.Filter.Length > 0,
            UiKey.Daily => currentDaily,
            UiKey.Added => s.AddedOnly,
            UiKey.Filter => s.AvailableOnly || s.Filter.Length > 0,
            _ => false
        };
        string caption(ShelfControl control) => control.Key switch
        {
            UiKey.Import => control.Part == ShelfPart.Footer ? "Ctrl + V   快速导入歌单" : s.Busy ? "读取中…" : "＋ 导入歌单",
            UiKey.Account => s.Home ? "音乐账号" : s.IsQueue ? s.Access.SignedIn ? "账号权限" : "网易云登录" : s.Access.Caption,
            UiKey.MatchFolder => s.Busy ? "匹配中…" : "匹配文件夹",
            UiKey.Refresh => s.Tab == 2 ? (s.Access.Hearts.Reading ? "正在同步…" : "刷新红心") : s.LoadingPick != 0 ? "取消读取" : "刷新推荐",
            UiKey.Clear => s.Confirm ? "确认清空" : "清空队列",
            UiKey.QQAccount => "QQ 账号",
            UiKey.Shuffle => Player.Linked ? "切回独立播放" : s.Shuffle ? "随机播放  ✓" : "随机播放",
            UiKey.Repeat => s.Repeat ? "单曲循环  ✓" : "单曲循环",
            UiKey.Back => s.Picks ? "‹  我的音乐库" : "返回音乐库",
            UiKey.PlayAll => "▶ 播放",
            UiKey.Locate => s.IsQueue ? "定位当前" : "定位",
            UiKey.Sort => s.Sort == SongSort.Original ? "排序" : s.Descending ? "降序" : "升序",
            UiKey.Filter => s.Filter.Length > 0 ? "清除搜索   ×" : s.AvailableOnly ? "显示全部   ›" : "仅看可播   ›",
            UiKey.Settings => "⚙  设置",
            UiKey.Queue => "播放队列  ›",
            UiKey.SavePick => s.StoredPick == null ? "＋ 加入音乐库" : "查看已存歌单  ›",
            UiKey.Platform => "前往原平台 ↗",
            UiKey.Added => s.AddedOnly ? "全部曲目  ›" : "新增可播  ›",
            UiKey.Update => s.List?.IsQQAlbum == true ? "更新专辑" : "更新歌单",
            UiKey.Remove => s.Confirm ? "确认移除" : "移除",
            _ => throw new InvalidOperationException($"Missing shelf label {control.Key}")
        };
        double left = s.Home ? 46 : 83;
        Text(dc, s.Title, left, s.Home ? 16 : 8, 23, ink, (int)(layout.TitleEnd - left), true);
        if (s.Picks)
        {
            Text(dc, $"网易云音乐   ·   为你推荐 {s.Count} 张歌单", 48, 75, 16, muted, 314);
            Text(dc, "点歌单名称查看曲目", 368, 76, 15, muted, 163);
        }
        else if (!s.Home)
        {
            string detail = s.IsQueue && (uint)s.ActiveIndex < s.Count ?
                $"{(Player.Linked ? "独立队列   ·   " : "")}第 {s.ActiveIndex + 1:N0} 首   /   {s.Count:N0} 首" :
                s.Net ? $"网易云音乐   ·   {s.List!.CountText}   ·   {s.Playable} 首可播" :
                s.Tab == 2 && s.Access.Hearts.Connected && s.Filter.Length == 0 ?
                    (s.Access.Hearts.Loaded ? $"网易云红心 {s.Access.Hearts.Count:N0} 首" : "网易云红心待核对") +
                    $"   ·   本机收藏 {s.Library.Liked.Count:N0} 首" :
                s.List == null ? $"{s.Count} 首" : $"{s.List.SourceLabel}   ·   {s.List.CountText}";
            bool notice = !s.IsQueue && s.Message != "";
            Text(dc, notice ? s.Message : detail, 84, 47, 14, notice ? accent : muted, 443);
        }

        var line = new Pen(muted, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        foreach (var item in layout.Controls)
        {
            var box = item.Box;
            var center = item.Center;
            int key = item.Key;
            bool down = item.Enabled && Down == key && s.PressedControl == item;
            bool hot = item.Enabled && s.Hover == key && s.HoverControl == item;
            bool chosen = active(key);
            Brush bg = down ? pressed : hot ? focus : chosen ? selected : milk;
            Brush fg = hot || down || chosen ? accent : ink;
            if (!item.Enabled) dc.PushOpacity(.46);
            if (down) { box.Y++; box.Height--; center.Y++; }
            switch (item.Part)
            {
                case ShelfPart.Back:
                case ShelfPart.Collapse:
                    {
                        dc.DrawEllipse(bg, null, center, 17, 17);
                        double angle = item.Part == ShelfPart.Back ? -90 : s.Dock?.Side switch
                        { VinylSide.Right => -90, VinylSide.Left => 90, VinylSide.Up => 180, _ => s.Offset > 0 ? 180 : 0 };
                        dc.PushTransform(new TranslateTransform(center.X, center.Y));
                        dc.PushTransform(new RotateTransform(angle));
                        var mark = hot || down ? new Pen(accent, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round } : line;
                        dc.DrawLine(mark, new Point(-6, 3), new Point(0, -3));
                        dc.DrawLine(mark, new Point(0, -3), new Point(6, 3));
                        dc.Pop(); dc.Pop();
                        break;
                    }
                case ShelfPart.Pill:
                    dc.DrawRoundedRectangle(bg, null, box, 18, 18);
                    Centered(dc, caption(item), box, 16, fg, true);
                    break;
                case ShelfPart.Search:
                    dc.DrawRoundedRectangle(bg, null, box, 18, 18);
                    Text(dc, s.Filter.Length > 0 ? $"{s.Count} 首  ·  {s.Filter}" : "搜索歌曲 / 拼音首字母",
                        box.X + 14, box.Y + 7, 15, hot ? accent : muted, (int)box.Width - 25);
                    break;
                case ShelfPart.Tab:
                    dc.DrawRoundedRectangle(bg, null, box, 16, 16);
                    int count = key switch { UiKey.Local => s.Library.Local.Count, UiKey.Liked => s.FavoriteCount, _ => s.Library.Recent.Count };
                    Text(dc, tabs[key - UiKey.Local], box.X + 14, box.Y + 5, 16, fg, 86, true);
                    string number = key == UiKey.Liked && s.Access.Hearts.Connected && !s.Access.Hearts.Loaded ? "…" : count.ToString();
                    Centered(dc, number, new Rect(box.Right - 58, box.Top, 52, box.Height), 15, muted);
                    break;
                case ShelfPart.Daily:
                    {
                        dc.DrawRoundedRectangle(bg, null, box, 18, 18);
                        var pen = new Pen(accent, 1.7);
                        dc.PushTransform(new TranslateTransform(box.Left, box.Top));
                        dc.DrawRoundedRectangle(null, pen, new Rect(17, 12, 21, 19), 4, 4);
                        dc.DrawLine(pen, new Point(17, 18), new Point(38, 18));
                        dc.DrawLine(pen, new Point(23, 9), new Point(23, 14));
                        dc.DrawLine(pen, new Point(32, 9), new Point(32, 14));
                        dc.DrawEllipse(accent, null, new Point(23, 24.5), 1.8, 1.8);
                        Text(dc, s.LoadingPick is UiKey.Daily or UiKey.PlayDaily ? "正在获取…" : "每日推荐", 53, 8, 17, fg, 122, true);
                        dc.Pop();
                        break;
                    }
                case ShelfPart.Listen:
                    {
                        dc.DrawEllipse(hot || down ? pressed : selected, null, center, 16, 16);
                        bool loading = s.LoadingPick == key || currentDaily && Player.Busy;
                        RowTransport(dc, center, accent, loading, currentDaily && Player.Playing);
                        break;
                    }
                case ShelfPart.Suggestions:
                    dc.DrawRoundedRectangle(bg, null, box, 18, 18);
                    for (int n = 0; n < 4; n++)
                        dc.DrawRoundedRectangle(n == 3 ? fg : accent, null,
                            new Rect(box.X + 18 + n % 2 * 12, box.Y + 11 + n / 2 * 12, 9, 9), 3, 3);
                    Text(dc, s.LoadingPick == key ? "正在获取…" : "推荐歌单", box.X + 54, box.Y + 8, 17, fg, 143, true);
                    dc.DrawLine(line, new Point(box.Right - 28, center.Y - 6), new Point(box.Right - 22, center.Y));
                    dc.DrawLine(line, new Point(box.Right - 22, center.Y), new Point(box.Right - 28, center.Y + 6));
                    break;
                case ShelfPart.Footer:
                    bool strong = key is UiKey.SavePick or UiKey.Queue or UiKey.Settings or UiKey.Back;
                    if (hot || down || chosen) dc.DrawRoundedRectangle(bg, null, box, 14, 14);
                    if (key == UiKey.Import) Text(dc, caption(item), box.Left + 9, box.Top + 5, 15, hot ? accent : muted, (int)box.Width - 12);
                    else Centered(dc, caption(item), box, strong ? 16 : 15, hot || down || chosen ? accent : strong ? ink : muted, strong);
                    break;
            }
            if (!item.Enabled) dc.Pop();
        }
        if (s.IsQueue)
            Text(dc, s.Message != "" ? s.Message : "右键歌曲可调整顺序或移除", 48, Shelf.Footer, 15, s.Message != "" ? accent : muted, 476);
        else if (s.Catalog && s.Message != "")
            Text(dc, s.Message, s.Picks ? 193 : 48, Shelf.Footer, 14, accent, s.Picks ? 192 : 234);
        else if (!s.Catalog && s.List == null && s.Filter.Length == 0)
            Text(dc, s.Tab == 2 && s.Access.Hearts.Connected ?
                s.Access.Hearts.Error.Length > 0 ? s.Access.Hearts.Error :
                s.Access.Hearts.Reading ? "正在同步网易云红心…" :
                s.Access.Hearts.Missing > 0 ? $"网易云红心 · {s.Access.Hearts.Missing} 首待加载" : "点红心同步网易云  ·  右键管理本机收藏"
                : "点击歌曲播放  ·  点击心形收藏", 48, Shelf.Footer, 15, muted, 476);
    }

    void RowTransport(DrawingContext dc, Point center, Brush color, bool busy, bool playing)
    {
        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        if (busy) dc.DrawRoundedRectangle(color, null, new Rect(-5, -5, 10, 10), 2, 2);
        else if (playing)
        {
            dc.DrawRoundedRectangle(color, null, new Rect(-6, -6, 4, 12), 2, 2);
            dc.DrawRoundedRectangle(color, null, new Rect(2, -6, 4, 12), 2, 2);
        }
        else
        {
            dc.PushTransform(new TranslateTransform(2, 0)); dc.PushTransform(new ScaleTransform(.68, .68));
            dc.DrawGeometry(color, null, next); dc.Pop(); dc.Pop();
        }
        dc.Pop();
    }
}
