using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Anaquel
{
    /// <summary>
    /// The Recycle Bin without any window: for what is done from the web, where a confirmation or an error dialog would pop up on this computer's
    /// screen, in front of nobody, and wait. The VisualBasic helper used by the desktop always shows error dialogs.
    /// </summary>
    internal static class RecycleBin
    {
        const uint FO_DELETE = 3;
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
        static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);

        /// <summary>Sends one file to the Recycle Bin; throws <see cref="IOException"/> when Windows refuses (in use, no Bin on that drive…).</summary>
        public static void Send(string path)
        {
            // Without a Bin (network and removable drives) the shell deletes for good, silently with these flags: refuse instead
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
                throw new IOException("no está en un disco local de este equipo, y ahí Windows lo borraría para siempre en lugar de mandarlo a la Papelera.");

            var operation = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = full + "\0\0", // a list of paths, ended by an empty one
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
            };
            var result = SHFileOperation(ref operation);
            if (result != 0 || operation.fAnyOperationsAborted) throw new IOException("Windows no lo dejó mandar a la Papelera (código " + result + ").");
            if (File.Exists(full)) throw new IOException("el fichero sigue en su sitio.");
        }
    }
}
