using System.Windows.Controls;
using System.Windows.Input;
using SonnyWave.Distribution;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    sealed partial class SettingsCenter
    {
        const string UpdateSummary = "右键唱片或托盘图标即可切换开机自启动。";

        internal PanelWindow BuildVersion(bool? installed = null, string? directory = null,
            Func<string?>? choosePackage = null)
        {
            var view = new PanelWindow(Win,F.Dark,"版本与更新","\uE895",500,w.test);
            string root = directory ?? LocalUpdate.Root;
            bool managed = installed ?? LocalUpdate.InstallerManaged;
            bool busy = false, closed = false, leaving = false;
            int page = 0;
            LocalUpdate? selection = null;
            string status = "";
            void Cancel()
            {
                if (busy) return;
                if (page == 0) view.Close();
                else if (page == 2) Licenses();
                else Home();
            }
            void Begin(int next)
            {
                page = next;
                view.ScrollHome();
            }
            void Lock(bool value)
            {
                busy = value;
                Available(view.CloseButton,!busy,"请等待校验完成");
            }
            void Text(string title,string name)
            {
                Begin(2);
                var copy = view.Label(ReleaseNotes.Read(name),12,false,true);
                copy.TextWrapping = TextWrapping.Wrap;
                view.Page(Line(view.Label(title,15,true),view.Button("返回许可列表",Cancel)),view.Card(copy));
            }
            void Licenses()
            {
                Begin(1);
                var items = ReleaseNotes.Credits.Select(row =>
                {
                    var button = view.Button("查看许可",()=>Text(row.Label,row.File));
                    System.Windows.Automation.AutomationProperties.SetName(button,"查看许可 · "+row.Label);
                    return view.Card(Line(view.Label(row.Label),button),8);
                });
                view.Page([Line(view.Label("开源组件与第三方声明",15,true),view.Button("返回",Cancel)),..items]);
            }
            void Details(LocalUpdate request)
            {
                selection = request;
                Begin(3);
                var confirm = view.Button(request.Rollback ? "退出并回退" : "退出并更新",null,true);
                var cancel = view.Button("取消",Cancel);
                var note = view.Label("将保存进度并退出，完成后请重新打开 Sonny wave。切换版本只替换程序，歌单和设置会保留。",13,false,true);
                confirm.Bind(async () =>
                {
                    if (busy || w.test || leaving || request != selection) return;
                    if (w.restoringSnapshot || w.backupJob is { IsCompleted:false } || w.importer != null ||
                        w.Drawer.Busy || w.libraryReadOnly || w.settingsStore.ReadOnly)
                    { note.Text = "请先结束导入或备份，并确认音乐库和设置可以保存。"; return; }
                    Lock(true);
                    Available(confirm,false,"正在检查文件"); Available(cancel,false,"正在检查文件");
                    note.Text = "正在核对程序并保存播放进度…";
                    try
                    {
                        if (!w.SaveForUpdate()) throw new IOException();
                        await Task.Run(request.Start);
                        leaving = true;
                        Lock(false);
                        view.Close();
                        _ = w.Dispatcher.InvokeAsync(w.Close);
                    }
                    catch
                    {
                        Lock(false);
                        Available(cancel,true,"");
                        cancel.Content = "返回";
                        note.Text = "没有启动切换。请检查目录写入权限和版本文件，再重新选择。";
                    }
                });
                view.Page(view.Card(view.Pair(request.Rollback ? "确认恢复上一版" : "确认使用本地更新包",
                        "v" + ReleaseInfo.Version + "  →  v" + request.Version)),
                    view.Card(note),
                    view.Card(view.Pair("数据和备份", request.Rollback
                        ? "回退不会撤销歌单和设置的更改。较早的版本可能无法读取新增功能，建议先在「存储与缓存」导出备份。"
                        : "更新后会保留当前程序作为上一版。建议先在「存储与缓存」导出歌单和设置的备份。")),
                    view.Card(view.Pair("已核对 SHA-256",request.Next)),
                    view.Label("校验值只用于检查文件完整性。请仅使用你信任的本地版本。",12,false,true),
                    Line(view.Label(""),Group(cancel,confirm)));
            }
            async Task Load(bool rollback)
            {
                if (busy || closed || managed || (w.test && directory == null)) return;
                string file = "";
                if (!rollback)
                {
                    if (choosePackage != null)
                    {
                        file = choosePackage() ?? "";
                        if (file.Length == 0) return;
                    }
                    else
                    {
                        if (w.test) return;
                        var dlg = new Microsoft.Win32.OpenFileDialog
                        { Title="选择与 SHA256SUMS.txt 保存在一起的更新包",Filter="Sonny wave 更新包|Sonny wave.zip;Sonny-wave-win-x64.zip" };
                        if (dlg.ShowDialog(view) != true) return;
                        file = dlg.FileName;
                    }
                }
                Lock(true);
                view.Page(view.Card(view.Pair("正在校验文件","不会在核对完成前替换当前程序。")));
                try
                {
                    var request = await Task.Run(()=>rollback ? LocalUpdate.Previous(root) :
                        LocalUpdate.InspectZip(root,file,ReleaseInfo.Version));
                    if (closed) { request?.Dispose(); return; }
                    if (request != null) { Details(request); return; }
                    status = "还没有可回退的版本。首次成功更新后会保留上一版。";
                }
                catch (InvalidOperationException) { status = "请选择更高版本的正式更新包。"; }
                catch
                {
                    status = rollback ? "上一版校验未通过，当前程序已保留。" :
                        "无法校验更新。请把 ZIP 更新包和原配的 SHA256SUMS.txt 放在同一文件夹。";
                }
                finally { Lock(false); }
                if (!closed) Home();
            }
            void Home()
            {
                selection?.Dispose(); selection = null;
                Begin(0);
                var info = view.Pair("Sonny wave  " + ReleaseInfo.Version,managed ? "当前用户安装版   /   Windows x64" : "免安装版   /   Windows x64");
                var edition = view.Card(Line(info,view.Button("第三方许可",Licenses)));
                UIElement Note(string heading,string summary)
                {
                    var item = view.Pair(heading,summary);
                    item.Margin = new Thickness(0,10,0,0);
                    return item;
                }
                var changes = view.Card(Column(view.Label("版本记录",16,true),
                    Note("快捷开关",UpdateSummary),
                    Note("登录后显示组件","按上次的桌面布局打开，保持暂停，不打断已打开的播放器。"),
                    Note("启动项管理","如果 Windows 停用了启动项，可以从常规设置打开系统启动页。")));
                if (managed)
                    view.Page(edition,changes,view.Card(view.Pair("通过安装包更新","退出播放器后打开新版 MSI。再次打开当前 MSI 可修复或卸载，卸载时可选择是否保留歌单和设置。")));
                else
                {
                    var update = view.Button("选择更新包",()=>_ = Load(false),true);
                    var undo = view.Button("回退上一版",()=>_ = Load(true));
                    bool found = (!w.test || directory != null) &&
                        File.Exists(Path.Combine(root,VersionSlot.DirectoryName,VersionSlot.OldFile));
                    Available(undo,found,"首次更新成功后才有可回退的版本");
                    var message = view.Label(status.Length>0 ? status :
                        "选择可信的 ZIP 更新包，校验文件 SHA256SUMS.txt 需与它放在一起。更新前会再次确认。",12,false,true);
                    message.Margin = new Thickness(0,5,0,0);
                    view.Page(edition,changes,view.Card(Column(view.Label("本地更新",15,true),message)),
                        Line(view.Label(found ? "已保留上一版" : "尚无历史版本",12,false,true),Group(undo,update)));
                }
            }
            view.PreviewKeyDown += (_,e)=>{ if (e.Key == Key.Escape) { e.Handled=true; Cancel(); } };
            view.Closing += (_,e)=>e.Cancel=busy;
            view.Closed += (_,_)=>{ closed=true; selection?.Dispose(); };
            Home();
            return view;
        }
    }

    bool SaveForUpdate()
    {
        if (closed || test || restoringSnapshot || libraryReadOnly || settingsStore.ReadOnly) return false;
        Drawer.Remember();
        CaptureSettings();
        return settingsStore.Save(S);
    }
}
