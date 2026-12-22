using System;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace SonnyWave.Setup
{
    internal static class SetupPlatform
    {
        internal const string Key = @"Software\Sonny wave\Installer";
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal static string Home => Path.Combine(Local, "Sonny wave");
        internal static string DefaultInstall => Path.Combine(Local, "Sonny wave Player");
        internal static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        internal static bool Busy()
        {
            try
            {
                if (!EventWaitHandle.TryOpenExisting(@"Local\SonnyWave.Window.71E218D7", out var signal)) return false;
                signal.Dispose();
                return true;
            }
            catch { return true; }
        }
        internal static void UpdateStartup(string previous, string next)
        {
            if (string.IsNullOrEmpty(previous) || LocalFolders.Same(previous,next)) return;
            string Command(string path) => "\"" + Path.Combine(path,"Sonny wave.exe") + "\" --startup";
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true);
            if (run == null || !string.Equals(run.GetValue("Sonny wave") as string,Command(previous),StringComparison.OrdinalIgnoreCase)) return;
            if (next.Length == 0) run.DeleteValue("Sonny wave",false);
            else run.SetValue("Sonny wave",Command(next),RegistryValueKind.String);
        }
    }
}
