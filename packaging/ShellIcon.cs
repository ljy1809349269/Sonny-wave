using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SonnyWave.Distribution
{
    // Windows can retain the old small icon for a previously viewed executable.
    // Capture its Shell identity before replacing the file, not from the new EXE.
    public sealed class ShellIcon
    {
        const uint SysIconIndex = 0x4000, ForShell = 2;
        const int Create = 2, UpdateItem = 0x2000;
        const uint PathW = 5, Flush = 0x1000;
        readonly string path;
        readonly bool existed;
        int image = -1, index;
        uint flags;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfoW
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IExtractIconW icon);
        }

        [ComImport, Guid("000214fa-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IExtractIconW
        {
            [PreserveSig] int GetIconLocation(uint options, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file,
                uint capacity, out int resource, out uint attributes);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr SHGetFileInfoW(string path, uint attributes, out FileInfoW info, int size, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern void SHUpdateImageW(string path, int index, uint flags, int image);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern void SHChangeNotify(int change, uint flags, string path, IntPtr unused);

        public ShellIcon(string playerPath)
        {
            path = Path.GetFullPath(playerPath);
            if (!String.Equals(Path.GetFileName(path), "Sonny wave.exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected the Sonny wave executable.");
            existed = File.Exists(path);
            if (!existed) return;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing a linked executable.");

            IShellItem item = null;
            IExtractIconW icon = null;
            try
            {
                Guid itemId = typeof(IShellItem).GUID, iconId = typeof(IExtractIconW).GUID;
                Guid ui = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5"); // BHID_SFUIObject
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out item) != 0 ||
                    item.BindToHandler(IntPtr.Zero, ref ui, ref iconId, out icon) != 0) return;
                var location = new StringBuilder(260);
                // Never invalidate a shared stock icon or another program's resource.
                if (icon.GetIconLocation(ForShell, location, 260, out index, out flags) != 0 ||
                    !String.Equals(location.ToString(), path, StringComparison.OrdinalIgnoreCase)) return;
                FileInfoW info;
                if (SHGetFileInfoW(path, 0, out info, Marshal.SizeOf(typeof(FileInfoW)), SysIconIndex) != IntPtr.Zero)
                    image = info.Index;
            }
            finally
            {
                if (icon != null) Marshal.ReleaseComObject(icon);
                if (item != null) Marshal.ReleaseComObject(item);
            }
        }

        public void Refresh()
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Missing or linked player after deployment.");
            if (image >= 0) SHUpdateImageW(path, index, flags, image);
            SHChangeNotify(existed ? UpdateItem : Create, PathW | Flush, path, IntPtr.Zero);
        }
    }
}
