#nullable enable
using System;
using System.IO;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;
using WixToolset.Dtf.WindowsInstaller;

namespace SonnyWave.Setup
{
    public static class SetupActions
    {
        static bool Uninstall(Session s) => string.Equals(s["REMOVE"],"ALL",StringComparison.OrdinalIgnoreCase);
        static bool Interactive(Session s) => s["UILevel"] == "5";
        static bool UpgradeRemoval(Session s) => !string.IsNullOrEmpty(s["UPGRADINGPRODUCTCODE"]);
        static void Notice(Session session, string message, InstallMessage kind = InstallMessage.Warning)
        {
            using var record = new Record(1);
            record.FormatString="[1]";
            record[1]=message;
            session.Message(kind,record);
        }
        static ActionResult Error(Session session, string message)
        {
            Notice(session,message,InstallMessage.Error);
            return ActionResult.Failure;
        }

        static SetupModel Read(Session s)
        {
            using var key = Registry.CurrentUser.OpenSubKey(SetupPlatform.Key);
            string? Previous(string name) => key?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            bool installed = !string.IsNullOrEmpty(s["Installed"]);
            string previous = Previous("InstallFolder") ?? (Previous("Version") != null || installed ?
                SetupPlatform.DefaultInstall : "");
            var model = new SetupModel(SetupPlatform.Home,SetupPlatform.Desktop,SetupPlatform.DefaultInstall,
                previous,Previous("DesktopLink") ?? "",s["ProductVersion"],installed,Uninstall(s));
            if (!installed)
            {
                if (s["INSTALLFOLDER"].Length != 0) model.Install = s["INSTALLFOLDER"];
                if (s["CACHEFOLDER"].Length != 0) model.Cache = s["CACHEFOLDER"];
                if (s["DESKTOPSHORTCUT"].Length != 0) model.Shortcut = s["DESKTOPSHORTCUT"] == "1";
            }
            return model;
        }

        internal static void Sta(Action task)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { task(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new InvalidOperationException("Setup UI failed",failure);
        }

        [CustomAction]
        public static ActionResult WaveChoose(Session s)
        {
            try
            {
                if (!Interactive(s) || UpgradeRemoval(s)) return ActionResult.Success;
                s["WAVEERASE"] = "";
                var m = Read(s);
                bool ok = false;
                Sta(() => ok = new SetupWindow(m).ShowDialog() == true);
                if (!ok) return ActionResult.UserExit;
                if (m.Remove)
                {
                    s["REMOVE"]="ALL";
                    s["WixUI_InstallMode"]="Remove";
                    if (m.Erase) s["WAVEERASE"]="confirmed";
                }
                else if (m.Repair)
                {
                    s["REINSTALL"]="ALL";
                    s["REINSTALLMODE"]="amus";
                    s["WixUI_InstallMode"]="Repair";
                }
                else
                {
                    s["INSTALLFOLDER"]=m.Install;
                    s["CACHEFOLDER"]=m.Cache;
                    s["DESKTOPSHORTCUT"]=m.Shortcut ? "1" : "0";
                    s["WixUI_InstallMode"]="Install";
                }
                return ActionResult.Success;
            }
            catch (Exception ex)
            {
                s.Log("Sonny setup interface: " + (ex.InnerException ?? ex).GetType().Name);
                return Error(s,"无法打开安装界面，请确认已安装 Windows 的 .NET Framework 4.8 组件。");
            }
        }

        // Called for both full and quiet installs. Never trust a path only
        // because the interactive wizard validated it in another process.
        [CustomAction]
        public static ActionResult WavePlan(Session s)
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                if (identity.IsSystem || s["ALLUSERS"].Length != 0)
                    return Error(s,"请以当前 Windows 用户身份安装。");
                // RemoveExistingProducts has its own costing pass. It gets no
                // command-line INSTALLFOLDER from the incoming version.
                if (UpgradeRemoval(s))
                {
                    using var key = Registry.CurrentUser.OpenSubKey(SetupPlatform.Key);
                    string? registered = key?.GetValue("InstallFolder",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    s["INSTALLFOLDER"]=LocalFolders.Normalize(registered ?? SetupPlatform.DefaultInstall);
                    return ActionResult.Success;
                }
                var m = Read(s);
                if (SetupPlatform.Busy()) return Error(s,"请从托盘退出 Sonny wave 后重试。");
                if (!m.Installed && s["DESKTOPSHORTCUT"].Length != 0 &&
                    s["DESKTOPSHORTCUT"] != "1" && s["DESKTOPSHORTCUT"] != "0") return Error(s,"桌面快捷方式选项无效。");
                string problem = m.Validate();
                if (problem.Length != 0) return Error(s,problem);
                s["INSTALLFOLDER"]=m.Install;
                s["WavePriorFolder"]=m.Original;
                s["WavePriorLink"]=m.PriorShortcut;
                s["WaveLink"]=m.Installed ? (m.PriorShortcut.Length == 0 ? "off" : m.PriorShortcut)
                    : m.Shortcut ? m.AvailableShortcut() : "off";
                s["WaveCache"]=!m.Installed && m.StorageReadable && !LocalFolders.Same(m.Cache,m.Storage.Selected) ? m.Cache : "";
                s["ARPINSTALLLOCATION"]=m.Install;
                s["WavePlanned"]="1";
                return ActionResult.Success;
            }
            catch (Exception ex)
            {
                s.Log("Sonny setup plan: " + ex.GetType().Name);
                return Error(s,"无法检查安装选项，请确认目录权限后重试。");
            }
        }

        // Windows Settings may request the basic MSI interface. Use its
        // native messages, defaulting to No. UILevel 2 never prompts or erases.
        static bool WantsErase(Session s)
        {
            if (Interactive(s)) return s["WAVEERASE"]=="confirmed";
            if (s["UILevel"]!="3" && s["UILevel"]!="4") return false;
            bool Ask(string note)
            {
                using var record = new Record(1);
                record.FormatString="[1]";
                record[1]=note;
                const int YesNoWarningDefaultNo = 0x134;
                return s.Message((InstallMessage)((int)InstallMessage.User | YesNoWarningDefaultNo),record)==MessageResult.Yes;
            }
            return Ask("已移除程序。还要删除本机歌单、设置、登录和缓存吗？选择「否」会保留数据。") &&
                Ask("免安装版也使用这份数据。确定删除本机个人数据和自动备份吗？操作无法撤销。音乐文件和自行导出的备份将保留。");
        }

        // After InstallFinalize, so an aborted or rolled-back installation
        // cannot change the user's preferences, shortcuts or personal files.
        [CustomAction]
        public static ActionResult WaveFinish(Session s)
        {
            if (UpgradeRemoval(s) || s["WavePlanned"]!="1") return ActionResult.Success;
            bool remove = Uninstall(s);
            string target = remove ? "" : s["INSTALLFOLDER"].TrimEnd('\\');
            string prior = s["WavePriorFolder"];
            void Try(Action action, string warning)
            {
                try { action(); }
                catch (Exception ex)
                {
                    s.Log("Sonny post-install: " + ex.GetType().Name);
                    Notice(s,warning);
                }
            }
            Try(() => SetupPlatform.UpdateStartup(prior,target),"原来的开机启动项未能更新。");
            Try(() => SetupModel.SyncShortcut(SetupPlatform.Desktop,prior,s["WavePriorLink"],target,
                remove ? "off" : s["WaveLink"]),"桌面入口未能更新。已有的其他快捷方式已保留。");
            if (!remove && s["WaveCache"].Length > 0)
                Try(() => ProfileStorage.Read(SetupPlatform.Home).Request(s["WaveCache"],target),
                    "缓存位置尚未更改。请在播放器的「存储与缓存」中重新选择。");
            if (remove && WantsErase(s))
            {
                if (SetupPlatform.Busy() || !RemoveProfile.Erase(SetupPlatform.Home))
                    Notice(s,"程序已卸载。部分个人数据正在使用或无法安全访问，已保留在本机。");
            }
            return ActionResult.Success;
        }
    }
}
