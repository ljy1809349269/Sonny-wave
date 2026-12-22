// Small .NET Framework helper. Only run by the app after explicit confirmation.
// Inputs and target are fixed siblings within the portable installation.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using SonnyWave.Distribution;

[assembly: AssemblyTitle("Sonny wave · 版本管理")]
[assembly: AssemblyCompany("Sonny wave")]
[assembly: AssemblyVersion("1.0.0.0")]

internal static class SwitchMain
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-check") return 0;
        int pid;
        if (args.Length != 4 || !int.TryParse(args[0], out pid) || pid <= 0 ||
            (args[1] != "update" && args[1] != "rollback") ||
            !VersionSlot.IsDigest(args[2]) || !VersionSlot.IsDigest(args[3])) return 2;
        var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        if (folder.Name != VersionSlot.DirectoryName || folder.Parent == null) return 3;
        var root = folder.Parent.FullName;
        bool rollback = args[1] == "rollback";
        string target = Path.Combine(root, VersionSlot.Entry);
        string source = Path.Combine(folder.FullName, rollback ? VersionSlot.OldFile : args[3] + ".pending");
        try
        {
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    if (!string.Equals(process.MainModule.FileName, target, StringComparison.OrdinalIgnoreCase)) return 4;
                    if (!process.WaitForExit(90000)) throw new IOException();
                }
            }
            catch (ArgumentException) { /* The owner already exited. */ }
            catch (InvalidOperationException) { /* The owner exited while checking it. */ }
            catch (System.ComponentModel.Win32Exception)
            {
                // The owner may disappear between GetProcessById and MainModule.
                // A live owner must never be skipped on access denial.
                if (VersionSlot.Active(root)) throw;
            }
            if (rollback && VersionSlot.Previous(root, args[2]) != args[3]) throw new InvalidDataException();
            VersionSlot.Apply(root, source, args[2], args[3]);
            if (!rollback && File.Exists(source) && VersionSlot.Hash(source) == args[3]) File.Delete(source);
            MessageBox.Show(rollback ? "已恢复上一版。重新打开 Sonny wave 即可使用。" :
                "已更新。重新打开 Sonny wave 即可使用。", "Sonny wave", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch
        {
            MessageBox.Show("无法完成版本切换。请确认程序已退出、文件未更改且目录可写。歌单和设置未被操作。",
                "Sonny wave", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 5;
        }
    }
}
