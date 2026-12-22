using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SonnyWave.Distribution {
    public static class IconResources {
        private const int RT_ICON = 3, RT_GROUP_ICON = 14;
        private const uint AsDataFile = 2, AsImageResource = 0x20;

        private delegate bool Visit(IntPtr module, IntPtr type, IntPtr name, IntPtr state);
        [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32")]
        private static extern bool FreeLibrary(IntPtr module);
        [DllImport("kernel32", CharSet=CharSet.Unicode)]
        private static extern bool EnumResourceNamesW(IntPtr module, IntPtr type, Visit visit, IntPtr state);
        [DllImport("kernel32", CharSet=CharSet.Unicode)]
        private static extern IntPtr FindResourceW(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32")]
        private static extern uint SizeofResource(IntPtr module, IntPtr data);
        [DllImport("kernel32")]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr info);
        [DllImport("kernel32")]
        private static extern IntPtr LockResource(IntPtr data);

        private static byte[] Resource(IntPtr module, IntPtr name, int type) {
            var info = FindResourceW(module, name, (IntPtr)type);
            uint n = info == IntPtr.Zero ? 0 : SizeofResource(module, info);
            if (n == 0 || n > 4 * 1024 * 1024) throw new InvalidDataException("Unexpected icon resource size.");
            var start = LockResource(LoadResource(module, info));
            if (start == IntPtr.Zero) throw new InvalidDataException("Cannot read icon.");
            var data = new byte[n];
            Marshal.Copy(start, data, 0, data.Length);
            return data;
        }

        // Load only resources from the packaged binary, without starting the app.
        public static int Check(string path, byte[] ico) {
            var module = LoadLibraryExW(path, IntPtr.Zero, AsDataFile | AsImageResource);
            if (module == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try {
                byte[] group = null;
                int count = 0;
                if (!EnumResourceNamesW(module, (IntPtr)RT_GROUP_ICON, (h, type, name, state) => {
                    count++;
                    try { group = Resource(h, name, RT_GROUP_ICON); } catch { return false; }
                    return true;
                }, IntPtr.Zero) || count != 1 || group == null)
                    throw new InvalidDataException("Expected one application icon.");
                int frames = BitConverter.ToUInt16(ico, 4);
                if (group.Length != 6 + 14 * frames || !group.AsSpan(0,6).SequenceEqual(ico.AsSpan(0,6)))
                    throw new InvalidDataException("Wrong icon group.");
                for (int i = 0; i < frames; i++) {
                    // Group entries use a resource ID where the ICO holds an offset.
                    int a = 6 + 14 * i, b = 6 + 16 * i;
                    byte[] data = Resource(module, (IntPtr)BitConverter.ToUInt16(group, a+12), RT_ICON);
                    int offset = BitConverter.ToInt32(ico, b+12), length = BitConverter.ToInt32(ico, b+8);
                    if (BitConverter.ToInt32(group, a+8) != length ||
                        !group.AsSpan(a,4).SequenceEqual(ico.AsSpan(b,4)) ||
                        !data.AsSpan().SequenceEqual(ico.AsSpan(offset, length)))
                        throw new InvalidDataException("Icon frame " + i + " differs from the master.");
                }
                return frames;
            } finally { FreeLibrary(module); }
        }
    }
}
