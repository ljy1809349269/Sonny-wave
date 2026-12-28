#nullable enable
using System;
using System.IO;
using Microsoft.Win32;

namespace SonnyWave
{
    internal enum StartupState { Off, On, DisabledByWindows, Registered, Conflict, Unavailable, PathTooLong }

    // Shared by the desktop app and MSI. The target comes from the current
    // process or the installer's own directory, never from an imported profile.
    internal sealed class StartupEntry
    {
        internal const string Name = "Sonny wave";
        internal const string Argument = "--startup";
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        readonly string key, approval, command;

        internal StartupEntry(string executable, string key = Run, string approval = Approval)
        {
            this.key = key;
            this.approval = approval;
            command = Command(executable);
        }

        static string Command(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) ||
                !string.Equals(Path.GetFileName(path), Name + ".exe", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Unexpected startup executable.");
            return "\"" + path + "\" " + Argument;
        }

        StartupState Registration(RegistryKey? run)
        {
            if (run == null) return StartupState.Off;
            var value = run.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) return StartupState.Off;
            return value is string text && run.GetValueKind(Name) == RegistryValueKind.String &&
                string.Equals(text, command, StringComparison.OrdinalIgnoreCase)
                ? StartupState.Registered : StartupState.Conflict;
        }

        internal StartupState Read()
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(key);
                var state = Registration(run);
                if (state != StartupState.Registered)
                    return state == StartupState.Off && command.Length > 260 ? StartupState.PathTooLong : state;
            }
            catch { return StartupState.Unavailable; }

            // Explorer may disable a Run entry without deleting it. This is
            // only a read-only hint. Unknown formats must not claim success.
            try
            {
                using var flags = Registry.CurrentUser.OpenSubKey(approval);
                var raw = flags?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) return StartupState.On;
                if (raw is byte[] bytes && bytes.Length == 12)
                {
                    switch (BitConverter.ToUInt32(bytes, 0))
                    {
                        case 2: case 6: return StartupState.On;
                        case 3: case 7: return StartupState.DisabledByWindows;
                    }
                }
            }
            catch { }
            return StartupState.Registered;
        }

        // An explicit switch action is the only path that may add a new entry.
        // Recheck ownership on the writable handle in case the menu is stale.
        internal StartupState Set(bool enabled)
        {
            try
            {
                using var run = enabled && command.Length <= 260
                    ? Registry.CurrentUser.CreateSubKey(key) : Registry.CurrentUser.OpenSubKey(key, true);
                var current = Registration(run);
                if (enabled && current == StartupState.Off && command.Length <= 260)
                    run?.SetValue(Name, command, RegistryValueKind.String);
                else if (!enabled && current == StartupState.Registered)
                    run!.DeleteValue(Name, false);
            }
            catch { /* Report the state Windows actually retained. */ }
            return Read();
        }

        // Run only after MSI commit. Never opt a fresh install in. Preserve
        // another installation's entry, including when removing this copy.
        internal static void UpdateInstaller(string previous, string next, string key = Run)
        {
            if (string.IsNullOrEmpty(previous) || LocalFolders.Same(previous, next)) return;
            var entry = new StartupEntry(Path.Combine(previous, Name + ".exe"), key);
            using var run = Registry.CurrentUser.OpenSubKey(key, true);
            if (run == null || entry.Registration(run) != StartupState.Registered) return;
            if (next.Length == 0) run.DeleteValue(Name, false);
            else
            {
                var target = Command(Path.Combine(next, Name + ".exe"));
                if (target.Length > 260) throw new PathTooLongException();
                run.SetValue(Name, target, RegistryValueKind.String);
            }
        }
    }
}
