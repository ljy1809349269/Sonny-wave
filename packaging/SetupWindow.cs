#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace SonnyWave.Setup
{
    internal sealed class SetupWindow : Window
    {
        static Brush Color(string hex)
        {
            var brush=(Brush)new BrushConverter().ConvertFromString("#" + hex)!;
            brush.Freeze();
            return brush;
        }
        static readonly Brush Ink = Color("172E46"), Muted = Color("496580"), Accent = Color("BC4713");
        readonly SetupModel model;
        readonly StackPanel page = new StackPanel { Margin = new Thickness(26,21,26,20) };
        readonly TextBlock error = Label("",13);
        readonly Func<string,string,string?> pick;
        readonly Func<bool> busy;
        internal bool Accepted { get; private set; }
        internal bool Canceled { get; private set; }

        internal SetupWindow(SetupModel model,Func<string,string,string?>? pick = null, Func<bool>? busy = null)
        {
            this.model = model;
            this.pick = pick ?? Pick;
            this.busy = busy ?? SetupPlatform.Busy;
            Title = model.Installed ? "管理 Sonny wave" : "安装 Sonny wave";
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;
            Foreground = Ink;
            Background = Color("ECF4FD");
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = Math.Min(624,Math.Max(400,SystemParameters.WorkArea.Width - 30));
            MaxHeight = Math.Max(360,SystemParameters.WorkArea.Height - 42);
            SizeToContent = SizeToContent.Height;
            UseLayoutRounding = true;
            using var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("SonnyWave.Icon");
            if (icon != null)
            {
                var frames = new IconBitmapDecoder(icon,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames;
                foreach (var frame in frames)
                    if (frame.PixelWidth == 96) { Icon = frame; break; }
            }
            Content = new ScrollViewer { Content=page, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false };
            error.Foreground = Accent;
            error.Margin = new Thickness(1,0,0,8);
            error.Visibility=Visibility.Collapsed;
            PreviewKeyDown += (_,e) => { if (e.Key==Key.Escape) { e.Handled=true; Cancel(); } };
            if (model.Removing) Uninstall();
            else if (model.Installed) Manage();
            else Install();
        }

        static TextBlock Label(string text,double size=14,bool bold=false,bool muted=false) =>
            new TextBlock { Text=text, FontSize=size, FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground=muted ? Muted : Ink, VerticalAlignment=VerticalAlignment.Center, TextWrapping=TextWrapping.Wrap };
        static StackPanel Column(params UIElement[] items)
        {
            var stack = new StackPanel();
            foreach (var child in items) stack.Children.Add(child);
            return stack;
        }
        static DockPanel Line(UIElement fill,UIElement right)
        {
            var row = new DockPanel();
            DockPanel.SetDock(right,Dock.Right);
            row.Children.Add(right);
            row.Children.Add(fill);
            return row;
        }
        static Border Card(params UIElement[] children) => new Border
        {
            Background=Color("FBFDFF"), Padding=new Thickness(16,13,16,13), CornerRadius=new CornerRadius(13),
            Margin=new Thickness(0,0,0,11), Child=Column(children)
        };
        static Button Button(string id,string name,Action run,bool primary=false,bool danger=false)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));
            border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
            var text = new FrameworkElementFactory(typeof(ContentPresenter));
            text.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            border.AppendChild(text);
            template.VisualTree=border;
            var result = new Button { Content=name,FontSize=14, FontWeight=FontWeights.SemiBold, Padding=new Thickness(17,7,17,7),
                MinHeight=35, Margin=new Thickness(9,0,0,0), Cursor=Cursors.Hand, Foreground=primary ? Brushes.White : Ink,
                Template = template };
            Brush normal = primary ? (danger ? Color("AC3027") : Accent) : Color("DBE9F7");
            result.Background=normal;
            result.MouseEnter += (_,__) => result.Background=primary ? (danger ? Color("92221E") : Color("9C380B")) : Color("C5DCF1");
            result.MouseLeave += (_,__) => result.Background=normal;
            result.GotKeyboardFocus += (_,__) => result.Background=primary ? Color("93370E") : Color("BAD8F4");
            result.LostKeyboardFocus += (_,__) => result.Background=normal;
            result.Click += (_,__) => run();
            AutomationProperties.SetAutomationId(result,id);
            return result;
        }
        void Header(string subtitle)
        {
            page.Children.Clear();
            error.Visibility=Visibility.Collapsed;
            var image = new Image { Source=Icon, Width=55, Height=55, Margin=new Thickness(0,0,14,0) };
            var row = new DockPanel { Margin=new Thickness(1,0,0,19) };
            row.Children.Add(image);
            row.Children.Add(Column(Label("Sonny wave",25,true),Label(subtitle + "   ·   v" + model.Version,13,false,true)));
            page.Children.Add(row);
        }
        void Footer(params Button[] buttons)
        {
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin=new Thickness(0,4,0,0) };
            foreach (var b in buttons) actions.Children.Add(b);
            // Reuse the inline error surface across maintenance pages.
            if (error.Parent is Panel parent) parent.Children.Remove(error);
            page.Children.Add(error);
            page.Children.Add(actions);
        }
        void Warn(string problem)
        {
            error.Text=problem;
            error.Visibility=Visibility.Visible;
            error.BringIntoView();
        }
        void Accept(bool repair=false,bool remove=false,bool erase=false)
        {
            if (busy()) { Warn("请先在托盘右键退出 Sonny wave，再继续。"); return; }
            model.Repair=repair;
            model.Remove=remove;
            model.Erase=remove && erase;
            Accepted=true;
            if (IsVisible) DialogResult=true;
        }
        void Cancel() { Canceled=true; if (IsVisible) DialogResult=false; }

        static string? Pick(string title,string current)
        {
            using var folder = new Forms.FolderBrowserDialog
            {
                Description=title, ShowNewFolderButton=true, SelectedPath=Directory.Exists(current) ? current : ""
            };
            return folder.ShowDialog() == Forms.DialogResult.OK ? folder.SelectedPath : null;
        }
        static TextBox Entry(string id,string label,string value)
        {
            var entry = new TextBox { Text=value, FontSize=13, Height=35, Padding=new Thickness(7,5,7,5),
                VerticalContentAlignment=VerticalAlignment.Center, MaxLength=240, BorderBrush=Color("B6CDE2"),
                Background=Color("F4F8FC"), Foreground=Ink, Margin=new Thickness(0,0,0,0) };
            AutomationProperties.SetName(entry,label);
            AutomationProperties.SetAutomationId(entry,id);
            return entry;
        }
        Border Destination(string title,string note, TextBox box, string id,string suffix)
        {
            var heading=Label(title,15,true);
            heading.Margin=new Thickness(0,0,0,8);
            var hint=Label(note,12,false,true);
            hint.Margin=new Thickness(0,7,0,0);
            var browse=Button(id,"浏览…",()=>
            {
                var path=pick("选择"+title,box.Text);
                if (string.IsNullOrEmpty(path)) return;
                box.Text=LocalFolders.Same(path!,box.Text) || string.Equals(Path.GetFileName(path),suffix,StringComparison.OrdinalIgnoreCase)
                    ? path : Path.Combine(path!,suffix);
                box.ScrollToEnd();
            });
            return Card(heading,Line(box,browse),hint);
        }
        void Install()
        {
            Header(model.Original.Length==0 ? "为当前用户安装" : "升级并保留歌单和设置");
            var install = Entry("InstallFolder","安装目录",model.Install);
            var cache = Entry("CacheFolder","缓存目录",model.Cache);
            page.Children.Add(Destination("安装目录","选择上级文件夹会自动补上程序目录名，也可以直接编辑完整路径。",install,"BrowseInstall","Sonny wave Player"));
            var area = Destination("缓存目录",model.StorageReadable ?
                "请选择本机 NTFS 磁盘。首次启动时迁移封面、网页缓存和网站登录资料，歌单与歌曲留在原处。" :
                "暂时无法读取原缓存配置。本次保留原位置，安装后可在设置中更改。",cache,"BrowseCache","Sonny wave Cache");
            area.Child.IsEnabled=model.StorageReadable;
            page.Children.Add(area);
            string kind=model.AvailableShortcut();
            var link = new CheckBox { Content="创建桌面快捷方式", IsChecked=model.Shortcut, IsEnabled=kind!="off", FontSize=15,
                FontWeight=FontWeights.SemiBold, Foreground=Ink, VerticalContentAlignment=VerticalAlignment.Center,
                Padding=new Thickness(4,0,0,0), Margin=new Thickness(0,1,0,7) };
            AutomationProperties.SetAutomationId(link,"DesktopShortcut");
            page.Children.Add(Card(link,Label(kind=="alt" ? "已有同名入口，将使用「Sonny wave (安装版)」。" :
                kind=="off" ? "无法安全创建新入口。安装后可以从开始菜单打开。" : "开始菜单会保留入口。安装前请先从托盘退出播放器。",12,false,true)));
            var apply=Button("Install",model.Original.Length==0 ? "安装" : "升级",() =>
            {
                model.Install=install.Text; model.Cache=cache.Text; model.Shortcut=link.IsChecked==true;
                string issue=model.Validate();
                if (issue.Length!=0) { Warn(issue); return; }
                Accept();
            },true);
            apply.IsDefault=true;
            Footer(Button("Cancel","取消",Cancel),apply);
        }
        void Manage()
        {
            Header("管理已安装的程序");
            page.Children.Add(Card(Label("修复安装",16,true),Label("重新检查程序文件与快捷方式，保留你的歌单和设置。",13,false,true)));
            page.Children.Add(Card(Label("卸载程序",16,true),Label("下一步可选择是否保留个人数据。",13,false,true)));
            Footer(Button("Cancel","取消",Cancel),Button("UninstallOptions","卸载…",Uninstall),
                Button("Repair","修复",()=>Accept(repair:true),true));
        }
        void Uninstall()
        {
            Header("卸载 Sonny wave");
            var keep = new CheckBox { Content="保留个人数据（推荐）", IsChecked=true, FontWeight=FontWeights.SemiBold, Foreground=Ink,
                FontSize=16, Padding=new Thickness(5,0,0,0), Margin=new Thickness(0,0,0,10) };
            AutomationProperties.SetAutomationId(keep,"KeepData");
            page.Children.Add(Card(keep,Label("保留歌单、收藏、设置、登录、自动备份和缓存。重装或用免安装版时可继续使用。",13,false,true)));
            page.Children.Add(Card(Label("音乐文件和你自行导出的备份会保留。",14,true),
                Label("卸载会移除程序、安装器创建的快捷方式和对应的开机启动项。",13,false,true)));
            var proceed=Button("Remove","仅卸载程序",() =>
            {
                if (keep.IsChecked==true) Accept(remove:true);
                else ConfirmErase();
            },true);
            keep.Checked += (_,__)=>proceed.Content="仅卸载程序";
            keep.Unchecked += (_,__)=>proceed.Content="继续确认…";
            Footer(Button("Cancel","取消",Cancel),proceed);
        }
        void ConfirmErase()
        {
            Header("最后确认");
            var warning=Label("同时删除本机个人数据？",18,true);
            warning.Foreground=Color("A72920");
            warning.Margin=new Thickness(0,0,0,9);
            page.Children.Add(Card(warning,Label("这会删除本机歌单、收藏、设置、登录资料、自动备份和缓存。免安装版也会失去这些数据。此操作无法撤销。",14)));
            page.Children.Add(Card(Label("云端账号、音乐文件和自行导出的备份不受影响。",13,false,true)));
            var back=Button("Back","返回",Uninstall);
            back.IsDefault=true;
            Footer(Button("Cancel","取消",Cancel),back,Button("Erase","卸载并删除个人数据",()=>Accept(remove:true,erase:true),true,true));
        }
    }
}
