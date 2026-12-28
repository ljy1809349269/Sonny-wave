using System;
using System.IO;
using System.Threading;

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
        internal static void UpdateStartup(string previous, string next) =>
            StartupEntry.UpdateInstaller(previous, next);
    }
}
