#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;
using SonnyWave.Setup;

internal static class SetupChecks
{
    static void Assert(bool ok,string note)
    {
        if (!ok) throw new InvalidOperationException(note);
        Console.WriteLine("OK " + note);
    }
    static IEnumerable<T> All<T>(DependencyObject root)
    {
        if (root is T item) yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach (var child in All<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    static FrameworkElement Render(SetupWindow w)
    {
        if (w.IsVisible || new System.Windows.Interop.WindowInteropHelper(w).Handle != IntPtr.Zero)
            throw new InvalidOperationException("Test dialog must not show.");
        var view=(FrameworkElement)w.Content;
        view.Measure(new Size(608,800));
        view.Arrange(new Rect(0,0,608,view.DesiredSize.Height));
        view.UpdateLayout();
        return view;
    }
    static T Find<T>(SetupWindow window,string id) where T:FrameworkElement =>
        All<T>(Render(window)).Single(b=>AutomationProperties.GetAutomationId(b)==id);
    static void Press(SetupWindow w,string id)
    {
        var button=Find<Button>(w,id);
        if (!button.IsEnabled) throw new InvalidOperationException("Disabled " + id);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Preview(SetupWindow w,string folder,string name)
    {
        var view=Render(w);
        var controls=All<Control>(view).Where(c=> c is Button || c is TextBox || c is CheckBox).ToList();
        foreach (var item in controls)
        {
            Rect bounds=item.TransformToAncestor(view).TransformBounds(new Rect(item.RenderSize));
            if(bounds.Y < 0 || bounds.Bottom>view.ActualHeight+1 || bounds.X<0 || bounds.Right>view.ActualWidth+1 ||
                bounds.Height<16 || bounds.Width<25 || AutomationProperties.GetAutomationId(item).Length==0)
                throw new InvalidOperationException("Control bounds " + name + " " + AutomationProperties.GetAutomationId(item) + " " + bounds);
        }
        int width=(int)Math.Ceiling(view.ActualWidth), height=(int)Math.Ceiling(view.ActualHeight);
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen())
        {
            dc.DrawRectangle(w.Background,null,new Rect(0,0,width,height));
            dc.DrawRectangle(new VisualBrush(view) { AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,
                Viewbox=new Rect(0,0,view.ActualWidth,view.ActualHeight) },null,new Rect(0,0,view.ActualWidth,view.ActualHeight));
        }
        image.Render(drawing);
        using var file=File.Create(Path.Combine(folder,name+".png"));
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image)); png.Save(file);
        Console.WriteLine("OK "+name+" rendered without HWND, "+controls.Count+" controls in bounds");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length!=2 || !Version.TryParse(args[1],out _)) throw new ArgumentException("Expected path and product version");
            string root=Path.GetFullPath(args[0]);
            if (Directory.Exists(root) || !LocalFolders.Within(root,Path.GetFullPath(".check"))) throw new InvalidOperationException();
            Directory.CreateDirectory(root);
            string home=Path.Combine(root,"personal"), desktop=Path.Combine(root,"desktop");
            string program=Path.Combine(root,"安装 位置"),cache=Path.Combine(root,"缓存 位置");
            Directory.CreateDirectory(desktop);
            SetupModel Model(bool installed=false,bool removing=false) =>
                new SetupModel(home,desktop,program,installed ? program : "","",args[1],installed,removing);
            var model = Model();
            var view=new SetupWindow(model,(title,value)=>title.Contains("缓存") ? cache : program,()=>false);
            var dir=Find<TextBox>(view,"InstallFolder");
            var location=Find<TextBox>(view,"CacheFolder");
            dir.Text=@"D:\Apps\Sonny wave Player";
            location.Text=@"D:\Music\Sonny wave Cache";
            Preview(view,root,"setup");
            Press(view,"BrowseInstall"); Press(view,"BrowseCache");
            Assert(dir.Text==Path.Combine(program,"Sonny wave Player") && location.Text==Path.Combine(cache,"Sonny wave Cache"),"folder button routing and dedicated names");
            dir.Text=home;
            Press(view,"Install");
            Assert(!view.Accepted && !File.Exists(Path.Combine(home,ProfileStorage.StateName)),"overlap rejected without persistent change");
            dir.Text=program; location.Text=cache;
            var link=Find<CheckBox>(view,"DesktopShortcut");
            Assert(link.IsChecked==true,"new install shortcut default");
            link.IsChecked=false;
            Press(view,"Install");
            Assert(view.Accepted && !model.Shortcut && model.Install==program && model.Cache==cache,"custom install and opt-out");
            view.Close();
            var cancel = new SetupWindow(Model(),(_,__)=>null,()=>false);
            Press(cancel,"BrowseCache");
            Press(cancel,"Cancel");
            Assert(cancel.Canceled && !cancel.Accepted,"browse cancel and wizard abort"); cancel.Close();
            var busy=new SetupWindow(Model(),null,()=>true); Press(busy,"Install");
            Assert(!busy.Accepted,"active player is not stopped"); busy.Close();
            var repair=Model(true);
            var maintain=new SetupWindow(repair,null,()=>false);
            Preview(maintain,root,"manage");
            Press(maintain,"Repair"); Assert(maintain.Accepted && repair.Repair && !repair.Remove && !repair.Erase,"repair only"); maintain.Close();
            var removal=Model(true);
            var uninstall=new SetupWindow(removal,null,()=>false);
            Press(uninstall,"UninstallOptions");
            Preview(uninstall,root,"remove");
            Assert(Find<CheckBox>(uninstall,"KeepData").IsChecked==true,"uninstall defaults to keep");
            Find<CheckBox>(uninstall,"KeepData").IsChecked=false;
            Press(uninstall,"Remove"); Preview(uninstall,root,"erase");
            Assert(!uninstall.Accepted && !removal.Erase,"opt-out alone does not delete");
            Press(uninstall,"Back");Press(uninstall,"Remove");
            Assert(uninstall.Accepted && removal.Remove && !removal.Erase,"back restores safe default");uninstall.Close();
            var direct=Model(true,true);
            var directView=new SetupWindow(direct,null,()=>false);
            Find<CheckBox>(directView,"KeepData").IsChecked=false;
            Press(directView,"Remove"); Press(directView,"Erase");
            Assert(directView.Accepted && direct.Remove && direct.Erase,"explicit second confirmation");directView.Close();

            Directory.CreateDirectory(program);
            string player=Path.Combine(program,"Sonny wave.exe");
            File.WriteAllText(player,"non executable fixture");
            Assert(Model().Validate().Length>0,"no overwrite of existing EXE");
            File.WriteAllText(model.Normal,"unrelated");
            Assert(model.AvailableShortcut()=="alt","name collision selects alternate shortcut");
            SetupModel.SyncShortcut(desktop,"","",program,"alt");
            Assert(File.ReadAllText(model.Normal)=="unrelated" && File.Exists(model.Alternate),"existing shortcut unchanged");
            SetupModel.SyncShortcut(desktop,program,"alt","","off");
            Assert(File.ReadAllText(model.Normal)=="unrelated" && !File.Exists(model.Alternate),"only own shortcut removed");
            File.WriteAllText(model.Alternate,"changed by owner");
            SetupModel.SyncShortcut(desktop,program,"alt","","off");
            Assert(File.ReadAllText(model.Alternate)=="changed by owner","customized shortcut preserved");
            foreach(var invalid in new[]{@"..\Songs",@"Z:",@"\\server\folder",@"C:\a\..\b",@"C:\apps:rename",@"C:\test\con",@"C:\apps\folder. "})
            {
                try { LocalFolders.Normalize(invalid); throw new InvalidOperationException("Bad path accepted"); }
                catch(IOException) { }
            }
            Assert(true,"relative, network, device and ambiguous paths blocked");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
