using System.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    static readonly ControlTemplate ReviewItem = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
          <Border x:Name="card" CornerRadius="15" Padding="13" Background="{TemplateBinding Background}"
              BorderBrush="Transparent" BorderThickness="1">
            <DockPanel>
              <Border x:Name="mark" DockPanel.Dock="Right" VerticalAlignment="Top" Width="22" Height="22"
                  CornerRadius="7" BorderBrush="#B47893A9" BorderThickness="1.5" Margin="12,6,2,0">
                <Path x:Name="tick" Data="M 0,5 L 4,9 L 12,0" Stroke="White" StrokeThickness="2"
                    StrokeLineJoin="Round" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Hidden"/>
              </Border>
              <ContentPresenter VerticalAlignment="Center" />
            </DockPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="mark" Property="Background" Value="#D25516"/>
              <Setter TargetName="mark" Property="BorderBrush" Value="#D25516"/>
              <Setter TargetName="tick" Property="Visibility" Value="Visible"/>
              <Setter TargetName="card" Property="BorderBrush" Value="#90EC8547"/>
            </Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="card" Property="BorderBrush" Value="#E6752F"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="card" Property="BorderBrush" Value="#E6752F"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="card" Property="Opacity" Value=".76"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    PanelWindow? importer;
    Action<string?, bool, bool>? appendImport;
    Action? folderUI;
    internal void NotifyFolderState() { folderUI?.Invoke(); SyncUI?.Invoke(); }
    internal void ShowImport(string? text = null, bool preview = false, bool paste = false)
    {
        if (importer != null)
        {
            if (importer.IsVisible) importer.Activate();
            if (paste || !string.IsNullOrWhiteSpace(text)) appendImport?.Invoke(text, preview, paste);
            return;
        }
        var win = BuildImporter(text, preview, paste);
        win.Show();
    }

    internal PanelWindow BuildImporter(string? text = null, bool preview = false, bool paste = false,
        Func<string, CancellationToken, IProgress<ImportProgress>?, Task<ImportReview>>? read = null)
    {
        var win = importer = new PanelWindow(this, F.Dark, "导入歌单", "\uE896", 452, test);
        var edit = new TextBox
        {
            Text = text ?? "",
            MaxLength = PlaylistLinks.MaxTextLength,
            Height = 102,
            Padding = new Thickness(4),
            BorderThickness = new Thickness(0),
            Foreground = win.Ink,
            CaretBrush = win.Ink,
            Background = Brushes.Transparent,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        System.Windows.Automation.AutomationProperties.SetName(edit, "歌单、专辑链接或分享文字");
        var info = win.Label("", 13, false, true); info.MinHeight = 38;
        var summary = win.Label("网易云音乐   /   QQ 音乐", 15, true);
        var hint = win.Label("打开歌单或 QQ 音乐专辑，选择「分享 → 复制链接」，粘贴到下方。", 13, false, true);
        hint.Margin = new Thickness(0, 7, 0, 13);
        var error = win.Label("", 13, true); error.Foreground = win.Accent;
        var primary = win.Button("预览歌单", null, true);
        var pasteButton = win.Button("从剪贴板粘贴", null);
        var footer = Line(win.Label($"每次最多 {PlaylistLinks.MaxBatch} 个链接，重复项自动合并。", 12, false, true), primary);
        string ProtectionNotice() => libraryStore.LegacyMismatch
            ? "新旧音乐库记录不一致，已保护原歌单。当前只读，可以预览。"
            : "音乐库暂时只读，可以预览。若文件被占用，解除占用后可重新检查。";
        var note = win.Label("", 12, false, true);
        note.Margin = new Thickness(1, 3, 0, 18);
        CancellationTokenSource? reading = null;
        bool alive = true, saving = false, editing = true;
        var waiting = new Queue<(string? Text, bool Preview)>();
        void Drain()
        {
            if (!alive || reading != null || saving || waiting.Count == 0) return;
            bool previewAny = false;
            while (waiting.TryDequeue(out var request))
            {
                Append(request.Text);
                previewAny |= request.Preview;
            }
            if (previewAny && error.Text.Length == 0) _ = Preview();
        }
        var model = new ImportViewModel(read ?? ReviewList);
        var choices = new Dictionary<(string Service, string Id), bool>();
        void Inspect()
        {
            error.Text = "";
            pasteButton.Content = string.IsNullOrWhiteSpace(edit.Text) ? "从剪贴板粘贴" : "追加粘贴";
            info.Text = model.Inspect(edit.Text);
            primary.Content = model.PreviewCaption;
            Available(primary, model.Valid > 0, "请先粘贴有效的歌单或专辑链接");
            primary.Visibility = primary.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            info.Foreground = primary.IsEnabled || string.IsNullOrWhiteSpace(edit.Text) ? win.Muted : win.Accent;
        }
        void Append(string? value)
        {
            if (!editing) Input();
            if (string.IsNullOrWhiteSpace(value)) { error.Text = "剪贴板中没有文字，请先复制分享链接"; return; }
            if (!string.IsNullOrWhiteSpace(edit.Text)) value = edit.Text.TrimEnd() + Environment.NewLine + value;
            if (value.Length > edit.MaxLength) { error.Text = "内容过长，请分批粘贴"; return; }
            edit.Text = value; edit.CaretIndex = edit.Text.Length;
            if (win.IsVisible) { edit.Focus(); edit.ScrollToEnd(); }
        }
        void Paste()
        {
            try { Append(Clipboard.GetText()); }
            catch (System.Runtime.InteropServices.COMException)
            {
                if (!editing) Input();
                error.Text = "剪贴板暂时被占用，请稍后重试";
            }
        }
        var folder = win.Button("添加本地文件夹", () => _ = MatchFolder(win));
        folderUI = () => Available(folder, !Drawer.Busy && !libraryReadOnly,
            libraryReadOnly ? "音乐库当前为只读" : "正在匹配本地文件夹");
        folderUI();
        var inputTitle = Line(summary, folder);
        var inputCard = win.Card(edit);
        var inputTools = Line(info, pasteButton);
        void Input()
        {
            editing = true;
            note.Text = libraryReadOnly ? ProtectionNotice() : "导入后直接点歌。需要登录时会打开对应平台的登录窗口。";
            note.Foreground = libraryReadOnly ? win.Accent : win.Muted;
            Inspect();
            win.Page(inputTitle, hint, inputCard, inputTools, error, note, footer);
            win.ScrollHome();
            if (win.IsVisible) edit.Focus();
        }
        edit.TextChanged += (_, _) => Inspect();
        async Task Preview()
        {
            if (reading != null || !primary.IsEnabled || saving || !alive) return;
            editing = false;
            using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            reading = job;
            var stage = win.Label("正在连接平台…", 16, true);
            var detail = win.Label("正在读取公开曲目", 13, false, true);
            detail.Margin = new Thickness(0, 9, 0, 12);
            var bar = new ProgressBar { Height = 6, IsIndeterminate = true, Foreground = win.Accent, Background = win.Soft, BorderThickness = new Thickness(0) };
            var cancel = win.Button("取消读取", () => { if (reading == job) job.Cancel(); });
            win.ScrollHome();
            win.Page(win.Card(Column(stage, detail, bar), 20), Line(win.Label("预览不会修改音乐库，可随时取消。", 13, false, true), cancel));
            var rows = new StackPanel();
            var selected = new List<(ImportReview Review, CheckBox Toggle)>();
            var unique = new HashSet<(string, string)>();
            int failed = 0, duplicates = 0, index = 0;
            var message = win.Label("", 13, false, true); message.MinHeight = 38;
            System.Windows.Automation.AutomationProperties.SetLiveSetting(message, System.Windows.Automation.AutomationLiveSetting.Polite);
            var save = win.Button("确认导入", null, true);
            save.Bind(Commit);
            bool checkedLibrary = false;
            void Selection()
            {
                foreach (var (review, toggle) in selected)
                    choices[(review.Incoming.Service, review.Incoming.Id)] = toggle.IsChecked == true;
                var chosen = selected.Where(x => x.Toggle.IsChecked == true).ToList();
                int n = chosen.Count;
                save.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
                Available(save, n > 0, "请先选择导入项");
                message.Foreground = libraryReadOnly && n > 0 ? win.Accent : win.Muted;
                if (libraryReadOnly && n > 0)
                {
                    save.Content = "重新检查音乐库";
                    message.Text = !checkedLibrary ? ProtectionNotice() : libraryStore.LegacyMismatch
                        ? "新旧记录仍有冲突，未写入。请保留两份数据，核对备份后再试。"
                        : "音乐库仍受保护，未写入。请保留原数据，关闭占用文件的程序后重试。";
                    return;
                }
                save.Content = n == 1 && chosen[0].Review.Previous != null ? "确认更新" :
                    n == 1 && chosen[0].Review.Incoming.IsQQAlbum ? $"导入 {chosen[0].Review.Incoming.Songs.Count} 首" : $"导入所选  ({n})";
                message.Text = selected.Count == 0 ? "音乐库未更改。可以修改链接或重新读取。" :
                    (n == 0 ? "点击上方条目选择要导入的内容" : $"已选 {n} 项   ·   点击条目可更改选择") +
                    (failed > 0 ? $"   ·   {failed} 项未完成" : "") + (duplicates > 0 ? $"   ·   合并 {duplicates} 个重复项" : "");
            }
            async void Commit()
            {
                if (reading != null || !alive || saving || !save.IsEnabled || editing) return;
                saving = true;
                try
                {
                    if (libraryReadOnly)
                    {
                        win.IsEnabled = false;
                        message.Text = "正在检查音乐库，已保留你的选择…";
                        bool ready = await RecheckLibrary();
                        if (!alive) return;
                        checkedLibrary = true;
                        Selection();
                        if (ready) message.Text = "音乐库可以保存了。请核对已选内容，再确认导入。";
                        return;
                    }
                    var chosen = selected.Where(x => x.Toggle.IsChecked == true).Select(x => x.Review).ToList();
                    if (chosen.Count == 0) return;
                    win.IsEnabled = false;
                    message.Text = "正在保存到本机…";
                    await CommitPlaylists(chosen);
                    if (alive && waiting.Count == 0) { saving = false; win.Close(); }
                    else if (alive) { edit.Clear(); choices.Clear(); }
                }
                catch (Exception e) { events.Record(AppEvent.LibraryWriteFailed); message.Foreground = win.Accent; message.Text = e is InvalidDataException ? e.Message : "保存失败，原音乐库未变。请检查存储空间后重试。"; }
                finally { saving = false; if (alive) { win.IsEnabled = true; Drain(); } }
            }
            void Explain(string title, string reason)
            {
                failed++;
                var details = win.Pair(title, reason);
                ((TextBlock)details.Children[1]).Foreground = win.Accent;
                // Failed items cannot be selected. Keep them visually distinct
                // from the successful cards that toggle on any part of the row.
                rows.Children.Add(new Border
                {
                    BorderBrush = win.Accent,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 1, 5, 2),
                    Margin = new Thickness(3, 6, 0, 14),
                    Child = details
                });
            }
            try
            {
                foreach (var link in model.Links)
                {
                    job.Token.ThrowIfCancellationRequested();
                    if (link.Error != null) { Explain(link.Service, link.Error); continue; }
                    int current = ++index;
                    stage.Text = $"{link.Service}   ·   {current} / {model.Valid}";
                    detail.Text = link.Id == null ? "正在确认分享内容…" : "正在读取曲目…"; bar.IsIndeterminate = true;
                    var progress = new Progress<ImportProgress>(msg =>
                    {
                        if (reading != job || index != current || !alive) return;
                        detail.Text = msg.Detail;
                        bar.IsIndeterminate = msg.Batches <= 0;
                        bar.Value = msg.Percent;
                    });
                    try
                    {
                        var row = await model.Read(link, job.Token, progress);
                        if (!unique.Add((row.Incoming.Service, row.Incoming.Id))) { duplicates++; continue; }
                        var list = row.Incoming;
                        if (row.Protected) { Explain(list.Name, row.Description(P.Access)); continue; }
                        string desc = list.Service + "   ·   " + row.Description(P.Access);
                        if (row.Partial) { desc += "\n平台只返回部分歌曲，勾选后仅导入已返回曲目。"; failed++; }
                        var pair = win.Pair(list.Name, desc);
                        var title = (TextBlock)pair.Children[0]; title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.ToolTip = list.Name;
                        if (model.Links.Count == 1 && list.Service == PlaylistLinks.QQ)
                        {
                            pair.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 10, 0, 5), Background = win.Soft });
                            int position = 0;
                            foreach (var song in list.Songs.Take(3))
                            {
                                var item = win.Label($"{++position:00}    {song.Title}" + (song.Artist.Length == 0 ? "" : $"    ·    {song.Artist}"), 13);
                                item.Margin = new Thickness(0, 3, 0, 1);
                                item.TextWrapping = TextWrapping.NoWrap; item.TextTrimming = TextTrimming.CharacterEllipsis;
                                pair.Children.Add(item);
                            }
                            var tip = win.Label((list.Songs.Count > 3 ? $"另有 {list.Songs.Count - 3} 首。 " : "") +
                                (list.Songs.All(song => song.File == null)
                                    ? "导入无需本地文件，播放权限由 QQ 音乐确认。"
                                    : "优先播放本地文件，其余曲目由 QQ 音乐确认播放权限。"), 12, false, true);
                            tip.Margin = new Thickness(0, 9, 0, 0);
                            pair.Children.Add(tip);
                        }
                        bool initial = !row.Partial && choices.GetValueOrDefault((list.Service, list.Id), true);
                        var toggle = new CheckBox
                        {
                            IsChecked = initial,
                            Template = ReviewItem,
                            Content = pair,
                            Background = win.Paper,
                            Foreground = win.Accent,
                            Cursor = Cursors.Hand,
                            Margin = new Thickness(0, 0, 0, 10)
                        };
                        Interactive(toggle);
                        System.Windows.Automation.AutomationProperties.SetName(toggle, list.Name + "，" + desc);
                        toggle.Checked += (_, _) => Selection();
                        toggle.Unchecked += (_, _) => Selection();
                        selected.Add((row, toggle));
                        rows.Children.Add(toggle);
                    }
                    catch (Exception ex) when (!job.IsCancellationRequested) { events.Record(AppEvent.ImportFailed); Explain(link.Service + "  ·  第 " + current + " 个链接", PlaylistLinks.Failure(ex)); }
                }
                job.Token.ThrowIfCancellationRequested();
                Selection();
                var back = win.Button("修改链接", Input);
                back.HorizontalAlignment = HorizontalAlignment.Left;
                bool empty = selected.Count == 0;
                var again = win.Button(empty ? "重新读取" : "重试未完成项", () => _ = Preview(), empty);
                var listArea = new ScrollViewer
                {
                    Content = rows,
                    Height = 222,
                    Focusable = false,
                    FocusVisualStyle = null,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                string heading = empty ? "暂时没有可导入的内容" : selected.All(x => x.Review.Incoming.IsQQAlbum) ? "核对专辑" :
                    selected.Any(x => x.Review.Incoming.IsQQAlbum) ? "核对歌单和专辑" : "核对歌单";
                if (P.Access.SignedIn && selected.Any(x => x.Review.Incoming.Service == PlaylistLinks.Net)) heading += "   ·   保存后将刷新账号权限";
                var titleLine = win.Label(heading, 16, true); titleLine.Margin = new Thickness(0, 0, 0, 12);
                UIElement actions = empty ? model.CanRetry ? Line(back, again) : back : Line(model.CanRetry ? Group(back, again) : back, save);
                win.Page(titleLine, listArea, message, actions);
                win.ScrollHome();
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { if (alive) { Input(); error.Text = "已取消，音乐库未更改"; } }
            catch (Exception) { if (alive) { Input(); error.Text = "预览失败，请重试"; } }
            finally { reading = null; Drain(); }
        }
        win.Closing += (_, args) => { if (saving && !closed) args.Cancel = true; };
        win.Closed += (_, _) =>
        {
            alive = false; reading?.Cancel(); waiting.Clear();
            if (importer == win) { importer = null; appendImport = null; folderUI = null; }
        };
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; if (reading != null) reading.Cancel(); else win.Close(); }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && edit.IsVisible) { e.Handled = true; _ = Preview(); }
        };
        appendImport = (value, start, clipboard) =>
        {
            // Snapshot a clipboard command at the time it was requested.
            if (clipboard)
            {
                try { value = Clipboard.GetText(); }
                catch (System.Runtime.InteropServices.COMException) { Hint("剪贴板暂时被占用，请稍后重试"); return; }
            }
            waiting.Enqueue((value, start));
            if (reading != null) reading.Cancel(); else Drain();
        };
        pasteButton.Bind(Paste);
        primary.Bind(() => _ = Preview());
        Input();
        win.Loaded += (_, _) =>
        {
            if (!win.IsVisible) return;
            edit.Focus();
            if (paste) Paste();
            if (preview) _ = Preview();
        };
        return win;
    }
}
