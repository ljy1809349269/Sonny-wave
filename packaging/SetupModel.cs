#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace SonnyWave.Setup
{
    internal sealed class SetupModel
    {
        internal readonly string Home, Desktop, Original, DefaultInstall;
        internal readonly bool Installed, Removing;
        internal readonly string Version;
        internal readonly string PriorShortcut;
        internal readonly ProfileStorage Storage;
        internal readonly bool StorageReadable;
        internal string Install, Cache;
        internal bool Shortcut;
        internal bool Repair, Remove, Erase;
        internal string Normal => Path.Combine(Desktop,"Sonny wave.lnk");
        internal string Alternate => Path.Combine(Desktop,"Sonny wave (安装版).lnk");

        internal SetupModel(string home,string desktop,string standard,string original,string mode,
            string version,bool installed,bool removing)
        {
            Home = home;
            Desktop = desktop;
            DefaultInstall = standard;
            Original = original;
            PriorShortcut = mode;
            Version = version;
            Installed = installed;
            Removing = removing;
            Install = original.Length == 0 ? standard : original;
            try { Storage = ProfileStorage.Read(home); StorageReadable = true; }
            catch { Storage = new ProfileStorage(home); }
            Cache = Storage.Selected;
            Shortcut = mode != "off" && AvailableShortcut() != "off";
        }

        const string ShortcutDescription = "Sonny wave · 桌面音乐组件";
        static string? LinkTarget(string link)
        {
            if (!LocalFolders.Regular(link)) return null;
            object? shell = null, lnk = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return null;
                shell = Activator.CreateInstance(type);
                lnk = type.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,new object[]{link});
                object? Get(string name) => lnk!.GetType().InvokeMember(name,System.Reflection.BindingFlags.GetProperty,null,lnk,null);
                return string.IsNullOrEmpty(Get("Arguments") as string) && Get("Description") as string == ShortcutDescription ?
                    Get("TargetPath") as string : null;
            }
            catch { return null; }
            finally
            {
                if (lnk != null) Marshal.ReleaseComObject(lnk);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        internal static void SyncShortcut(string desktop,string previous,string prior,string target,string mode)
        {
            if (desktop.Length == 0 || !LocalFolders.Plain(desktop,true)) return;
            string Link(string which) => Path.Combine(desktop,which == "alt" ? "Sonny wave (安装版).lnk" : "Sonny wave.lnk");
            bool Ours(string path)
            {
                if (previous.Length == 0 || (prior != "normal" && prior != "alt") || !LocalFolders.Same(path,Link(prior))) return false;
                var stored = LinkTarget(path);
                return stored != null && LocalFolders.Same(stored, Path.Combine(previous,"Sonny wave.exe"));
            }
            if ((prior == "normal" || prior == "alt") && mode != prior && Ours(Link(prior))) File.Delete(Link(prior));
            if (target.Length == 0 || (mode != "normal" && mode != "alt")) return;
            string path = Link(mode), player = Path.Combine(target,"Sonny wave.exe");
            if (!LocalFolders.Regular(player)) throw new IOException();
            if (File.Exists(path) && !Ours(path)) throw new IOException("已有其他同名入口，已保留。");
            Directory.CreateDirectory(desktop);
            string temp = Path.Combine(desktop,".Sonny-" + Guid.NewGuid().ToString("N") + ".lnk");
            object? shell = null, item = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                item = ((dynamic)shell!).CreateShortcut(temp);
                dynamic lnk = item!;
                lnk.TargetPath = player;
                lnk.Description = ShortcutDescription;
                lnk.IconLocation = player + ",0";
                lnk.WorkingDirectory = target;
                lnk.Save();
                if (!string.Equals(LinkTarget(temp),player,StringComparison.OrdinalIgnoreCase)) throw new IOException();
                if (Ours(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally
            {
                if (item != null) Marshal.ReleaseComObject(item);
                if (shell != null) Marshal.ReleaseComObject(shell);
                if (LocalFolders.Regular(temp)) File.Delete(temp);
            }
        }

        internal string AvailableShortcut()
        {
            if (Desktop.Length == 0 || !LocalFolders.Plain(Desktop,true)) return "off";
            bool Free(string path,string mode)
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return true;
                var target = Original.Length != 0 && PriorShortcut == mode ? LinkTarget(path) : null;
                return target != null && LocalFolders.Same(target,Path.Combine(Original,"Sonny wave.exe"));
            }
            if (PriorShortcut == "alt" && Free(Alternate,"alt")) return "alt";
            if (Free(Normal,"normal")) return "normal";
            return Free(Alternate,"alt") ? "alt" : "off";
        }

        internal string Validate()
        {
            try
            {
                if (Installed || Remove) return "";
                Install = LocalFolders.Check(Install,Home,false,Storage.Custom ? Storage.Base : null,true);
                var target = Path.Combine(Install,"Sonny wave.exe");
                if (Directory.Exists(target) || File.Exists(target) &&
                    (!LocalFolders.Same(Install,Original) || !LocalFolders.Regular(target)))
                    return "该文件夹已有同名程序。请选择其他文件夹，原程序不会被覆盖。";
                if (StorageReadable && (!LocalFolders.Same(Cache,Storage.Selected) || Storage.Custom || Storage.Pending))
                    Cache = LocalFolders.Check(Cache,Home,true,Install,true);
                if (Shortcut && AvailableShortcut() == "off") return "桌面已有同名入口。请取消勾选，已有快捷方式会保留。";
                return "";
            }
            catch (UnauthorizedAccessException) { return "没有写入权限，请选择当前用户可写的文件夹。"; }
            catch (IOException e) { return e.Message; }
            catch { return "路径不可用，请检查磁盘、目录名称和写入权限。"; }
        }
    }
}
