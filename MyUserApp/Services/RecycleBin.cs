using System.IO;
using System.Runtime.InteropServices;

namespace MyUserApp.Services
{
    /// <summary>Sends a file to the Windows Recycle Bin (so a deleted report image can still be restored).</summary>
    public static class RecycleBin
    {
        /// <summary>Moves the file to the Recycle Bin. Returns null on success, otherwise the reason.</summary>
        public static string Send(string path)
        {
            if (Override != null) return Override(path);
            bool folder = Directory.Exists(path);         // L7: a report's folders go to the bin as well
            if (!folder && !File.Exists(path)) return null;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = Path.GetFullPath(path) + "\0\0",   // double-null-terminated list
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
            };
            int rc = SHFileOperation(ref op);
            if (rc != 0) return $"Windows error 0x{rc:X}";
            if (op.fAnyOperationsAborted) return "cancelled";
            return (folder ? Directory.Exists(path) : File.Exists(path)) ? "it is still there" : null;
        }

        /// <summary>Tests only: replaces the real Recycle Bin (so test runs leave nothing in the user's bin).</summary>
        internal static Func<string, string> Override;

        const uint FO_DELETE = 0x0003;
        const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
    }
}
