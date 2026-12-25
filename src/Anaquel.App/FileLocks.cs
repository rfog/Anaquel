using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Anaquel
{
    /// <summary>Which processes have a file open (Restart Manager), to say who blocks a save instead of a bare «no se puede quitar el archivo».</summary>
    internal static class FileLocks
    {
        [StructLayout(LayoutKind.Sequential)]
        struct UniqueProcess { public int ProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME StartTime; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessInfo
        {
            public UniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TsSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, string key);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint apps, UniqueProcess[] processes, uint services, string[] serviceNames);
        [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[] info, out uint reasons);

        /// <summary>Names of the programs that hold the file open ("Synology Drive", "Microsoft Edge WebView2"…); empty when none is found or the query fails.</summary>
        public static List<string> Holders(string path)
        {
            var names = new List<string>();
            uint session;
            try
            {
                if (RmStartSession(out session, 0, Guid.NewGuid().ToString("N")) != 0) return names;
                try
                {
                    if (RmRegisterResources(session, 1, new[] { path }, 0, null, 0, null) != 0) return names;
                    uint needed = 0, count = 0, reasons;
                    var result = RmGetList(session, out needed, ref count, null, out reasons);
                    if (result != 234 && result != 0) return names; // 234 = more data: the size is known now
                    var info = new ProcessInfo[Math.Max(needed, 1u)];
                    count = (uint)info.Length;
                    if (RmGetList(session, out needed, ref count, info, out reasons) != 0) return names;
                    for (var i = 0; i < count; i++)
                    {
                        var name = string.IsNullOrEmpty(info[i].AppName) ? "proceso " + info[i].Process.ProcessId : info[i].AppName;
                        if (!names.Contains(name)) names.Add(name);
                    }
                }
                finally { RmEndSession(session); }
            }
            catch (Exception) { /* the query is only a hint */ }
            return names;
        }
    }
}
