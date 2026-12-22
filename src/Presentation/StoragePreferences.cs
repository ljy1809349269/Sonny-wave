using System.Diagnostics;
using System.Windows.Controls;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    long BrowserMemory()
    {
        long total = 0;
        try
        {
            var environment = webAccount is { Ready: true } account ? account.Browser.CoreWebView2.Environment : qqSite?.Environment;
            if (environment == null) return 0;
            foreach (var info in environment.GetProcessInfos())
            {
                try { using var proc = Process.GetProcessById(info.ProcessId); total += proc.WorkingSet64; }
                catch { }
            }
        }
        catch { }
        return total;
    }

    sealed partial class SettingsCenter
    {
        internal PanelWindow BuildCacheWindow(Func<string?>? pick = null)
        {
            var store = w.storage;
            var dialog = new PanelWindow(Win, F.Dark, "缓存目录", "\uE8B7", 375, w.test);
            string selection = store.Choice.Selected;
            string Standard() => store.Location.Standard;
            string Display(string path) => LocalFolders.Same(path, Standard())
                ? @"默认位置   %LOCALAPPDATA%\Sonny wave\Cache" : path;
            var current = dialog.Label(Display(store.Location.Base), 13, false, true);
            current.ToolTip = store.Location.Area;
            var next = dialog.Label(Display(selection), 13);
            var feedback = dialog.Label("", 12, false, true);
            feedback.Margin = new Thickness(0, 6, 0, 0);
            feedback.MinHeight = 28;
            var save = dialog.Button("保存位置", null, true);
            bool busy = false;
            void Refresh()
            {
                next.Text = Display(selection);
                next.ToolTip = selection;
                bool changed = !LocalFolders.Same(selection,store.Choice.Selected);
                Available(save,changed,"请选择不同的缓存目录");
                feedback.Text = changed ? (LocalFolders.Same(selection,store.Location.Base) ?
                    "将取消待生效的更改，继续使用当前目录。" : "下次启动时迁移。空间不足或文件占用时将保留原位置。") :
                    store.Choice.Pending ? "已保存，退出并重新打开播放器后生效。" : store.LocationMessage;
            }
            var browse = dialog.Button("选择文件夹", () =>
            {
                if (busy) return;
                string? chosen;
                if (pick != null) chosen = pick();
                else
                {
                    if (w.test) return;
                    var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择缓存目录，程序将创建专用子目录" };
                    if (Directory.Exists(selection)) picker.InitialDirectory = selection;
                    chosen = picker.ShowDialog(dialog) == true ? picker.FolderName : null;
                }
                if (string.IsNullOrWhiteSpace(chosen)) return;
                selection = Path.GetPathRoot(chosen) == chosen ? Path.Combine(chosen,"Sonny wave Cache") : chosen;
                Refresh();
            });
            var reset = dialog.Button("恢复默认", () => { selection = Standard(); Refresh(); });
            var cancel = dialog.Button("取消", dialog.Close);
            dialog.Closing += (_, args) => args.Cancel = busy;
            dialog.PreviewKeyDown += (_,e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape && !busy) { dialog.Close(); e.Handled = true; }
            };
            save.Bind(async () =>
            {
                if (busy || !save.IsEnabled) return;
                busy = true;
                var controls = new[] { browse,reset,save,cancel,dialog.CloseButton };
                foreach (var item in controls) Available(item,false,"正在检查目录");
                feedback.Text = "正在检查目录和写入权限…";
                string? error = null;
                try { await Task.Run(() => store.ChooseDirectory(selection)); }
                catch (IOException ex) { error = ex.Message; }
                catch { error = "该目录不可用，请选择其他本机可写目录。"; }
                busy = false;
                if (error != null)
                {
                    foreach (var item in controls) Available(item,true,"");
                    feedback.Text = error;
                    return;
                }
                dialog.Close();
                if (alive && Current == SettingsPage.Storage)
                    await Space(store.Choice.Pending ? "目录已保存。请从托盘退出并重新打开播放器，完成迁移。" : "已保留当前缓存位置。");
            });
            Refresh();
            dialog.Page(dialog.Card(Column(dialog.Label("正在使用",14,true),current)),
                dialog.Card(Column(Line(dialog.Label("下次启动",14,true),Group(reset,browse)),next)),
                dialog.Label("请选择本机 NTFS 磁盘。封面、网页缓存和网站登录资料一起迁移。\n歌单、设置和音乐文件留在原处。",13,false,true),
                feedback, Line(dialog.Label(""),Group(cancel,save)));
            return dialog;
        }

        async Task Space(string? feedback = null)
        {
            int revision = ++version;
            bool Here() => alive && revision == version;
            string Size(long bytes) => StorageReport.Size(bytes);
            Page(Win.Card(Win.Label("正在统计存储空间…", 14, false, true)));
            StorageReport report;
            try { report = await Task.Run(w.storage.Measure); }
            catch
            {
                if (Here()) Page(Win.Card(Line(Win.Label("无法读取用量，请检查存储权限。"), Win.Button("重试", () => _ = Space()))));
                return;
            }
            if (!Here()) return;
            var covers = MusicSources.Shared.NetEase.Covers;
            long browser = w.BrowserMemory();
            using var process = Process.GetCurrentProcess();
            var header = Line(Win.Label("本机数据", 15, true), Win.Label(Size(report.Total), 20, true));
            var meter = new Grid
            {
                Height = 7,
                Margin = new Thickness(0, 7, 0, 9),
                Background = Win.Soft
            };
            meter.SizeChanged += (_, e) => meter.Clip = new RectangleGeometry(new Rect(e.NewSize), 4, 4);
            void Part(long bytes, int color)
            {
                if (bytes <= 0) return;
                meter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(bytes, GridUnitType.Star) });
                var bar = new Border { Background = Win.Paint(color, color) };
                Grid.SetColumn(bar, meter.ColumnDefinitions.Count - 1); meter.Children.Add(bar);
            }
            Part(report.Library + report.Preferences, 0x5b94c1);
            Part(report.Backups + report.Diagnostics, 0x91b9dc);
            Part(report.Other, 0x78b5a7); Part(report.Cache + report.Script, 0xe48643); Part(report.Artwork, 0xf6ac6b);
            var data = Win.Label($"歌单与偏好  {Size(report.Library + report.Preferences)}    ·    备份  {Size(report.Backups)}    ·    诊断日志  {Size(report.Diagnostics)}", 12, false, true);
            var website = Win.Label($"网页与脚本  {Size(report.Cache + report.Script)}    ·    封面  {Size(report.Artwork)}    ·    其他网站数据  {Size(report.Other)}", 12, false, true);
            website.Margin = new Thickness(0, 4, 0, 0);
            var note = Win.Label(feedback ?? (report.Partial ? "部分目录无法统计，清理量仅供参考。" :
                w.storage.LocationMessage.Length > 0 ? w.storage.LocationMessage :
                w.storage.Choice.Pending ? "缓存目录已更改，下次启动后生效。" :
                "仅清理网页和封面缓存，保留歌单、歌曲、备份与登录。"), 12, false, true);
            note.MinHeight = 34; note.Margin = new Thickness(0, 4, 0, 0);
            var clear = Win.Button("清理缓存", null, true);
            var folder = Win.Button("缓存目录", () => BuildCacheWindow().ShowDialog());
            Available(folder,!w.cleaning && !w.settingsStore.ReadOnly, w.cleaning ? "正在清理缓存" : "数据只读，无法更改目录");
            var cancel = Win.Button("取消", () => _ = Space());
            cancel.Visibility = Visibility.Collapsed;
            var reload = Win.Button("重新统计", () => _ = Space());
            bool confirm = false;
            clear.Bind(async () =>
            {
                if (w.cleaning) return;
                if (!confirm)
                {
                    confirm = true; clear.Content = "确认清理"; cancel.Visibility = Visibility.Visible;
                    note.Text = $"预计可清理磁盘 {Size(report.Clearable)}，并清空内存封面。当前歌曲继续播放。";
                    return;
                }
                foreach (var button in new[] { clear, reload, cancel, folder }) Available(button, false, "正在清理缓存");
                w.cleaning = true;
                note.Text = "正在清理可重建的缓存…";
                string result;
                try
                {
                    covers.Clear(); P.LocalCovers?.Clear();
                    w.Drawer.Covers.Clear(); w.Drawer.Revision++;
                    await Task.Run(() => w.storage.CoverFiles.Trim(true));
                    if (report.Cache + report.Script > 0)
                    {
                        await w.storage.ClearWebCache(w);
                        await Task.Delay(560);
                    }
                    var after = await Task.Run(w.storage.Measure);
                    long delta = report.Clearable - after.Clearable;
                    result = report.Partial || after.Partial ? "已请求清理，部分目录无法统计。" :
                        delta > 0 ? $"缓存实际减少 {Size(delta)}。浏览网页时可能重新生成。" :
                        report.Clearable == 0 ? "已清空内存封面缓存。" : "已请求清理，磁盘占用暂未下降。";
                }
                catch { w.events.Record(AppEvent.CacheCleanupFailed); result = "部分缓存未能清理，请重新统计或稍后再试。"; }
                finally { w.cleaning = false; }
                if (Here()) await Space(result);
            });
            Available(clear, !w.cleaning && (report.Clearable != 0 || covers.Bytes > 0 || P.LocalCovers?.Bytes > 0),
                w.cleaning ? "正在清理缓存" : "暂时没有可清理的缓存");
            int[] limits = [0, 64, 128, 256];
            var cap = Choice(["手动", "64 MB", "128 MB", "256 MB"], Array.IndexOf(limits, S.CacheThresholdMB), i =>
            {
                S.CacheThresholdMB = limits[i]; w.Save(); _ = Space("已保存网页缓存的自动清理阈值。");
            });
            var overview = Win.Card(Column(header, meter, data, website), 13);
            var clean = Win.Card(Column(Line(Win.Label("预计可清理  " + Size(report.Clearable), 15, true), Group(folder, cancel, clear)), note), 12);
            var threshold = Line(Win.Label("网页自动清理", 14, true), cap);
            var policy = Win.Label("启动后每 30 分钟检查，网页播放时跳过。封面最多 100 MB，14 天过期。", 12, false, true);
            policy.Margin = new Thickness(0, 7, 0, 0);
            var memory = Win.Card(Line(Win.Pair($"进程内存  {Size(process.WorkingSet64)}   ·   网页组件  {Size(browser)}",
                $"音频缓冲  {Size(P.BufferedBytes)}    /    内存封面  {Size(covers.Bytes + (P.LocalCovers?.Bytes ?? 0))}"), reload), 11);
            var export = Win.Button("导出备份", null);
            var import = Win.Button("恢复备份", null);
            void BackupButtons(bool busy)
            {
                bool writable = !w.libraryReadOnly && !w.settingsStore.ReadOnly;
                foreach (var button in new[] { export, import })
                    Available(button, writable && !busy, writable ? "正在处理备份" : "数据为只读，无法操作备份");
            }
            export.Bind(async () =>
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存新的歌单与设置备份",
                    FileName = $"Sonny wave {DateTime.Now:yyyy-MM-dd HH-mm-ss}.zip",
                    Filter = "ZIP 备份|*.zip",
                    AddExtension = true,
                    OverwritePrompt = false
                };
                if (dialog.ShowDialog(Win) != true) return;
                if (File.Exists(dialog.FileName)) { note.Text = "请使用新的文件名。"; return; }
                BackupButtons(true);
                note.Text = "正在导出并校验…";
                string message;
                try { await w.Backup(dialog.FileName); message = "备份已校验。含歌单和本机路径，请妥善保管。"; }
                catch { message = "未能导出，请检查目录和剩余空间。"; }
                if (Here()) await Space(message);
            });
            import.Bind(async () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "恢复 Sonny wave 备份", Filter = "ZIP 备份|*.zip" };
                if (dialog.ShowDialog(Win) != true) return;
                BackupButtons(true);
                BackupArchive.Snapshot read;
                try { read = await Task.Run(() => BackupArchive.Read(dialog.FileName)); }
                catch { if (Here()) note.Text = "这份备份不完整或不受支持。现有数据未改动。"; return; }
                finally { if (Here()) BackupButtons(false); }
                if (!Here()) return;
                bool complete = false;
                Confirm("恢复备份", $"将用备份中的 {read.Library.Lists.Count} 份歌单、{read.Library.Liked.Count} 条收藏和设置替换当前内容。会先保存现状，再暂停独立播放。请只使用自己的备份。", "确认恢复",
                    async () => { await w.RestoreBackup(read); complete = true; });
                if (complete)
                {
                    Rebuild(SettingsPage.Storage); w.Hint("已恢复歌单和设置，保留了恢复前的备份", 5);
                }
            });
            BackupButtons(w.backupJob is { IsCompleted: false });
            Page(overview, clean, Win.Card(Column(threshold, policy), 12), memory,
                Line(Win.Label("备份含本机路径，不含音频或登录数据", 12, false, true), Group(export, import)));
        }
    }
}
