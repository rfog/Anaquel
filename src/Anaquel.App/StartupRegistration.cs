using System.Diagnostics;
using Microsoft.Win32;

namespace Anaquel
{
    /// <summary>"Start with Windows": a per-user Run entry that launches the app hidden in the tray.</summary>
    internal static class StartupRegistration
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // A data folder other than the default (automated tests) gets its own entry, so it never touches the real one
        static string ValueName => Config.IsDefaultDir ? "Anaquel" : "Anaquel-" + Config.Suffix;

        /// <summary>The pre-rename app registered itself as "DevonWin" (or "DevonWin-hash"): remove those entries. True if any was there.</summary>
        public static bool RemoveLegacyEntries()
        {
            var removed = false;
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) return false;
                foreach (var name in key.GetValueNames())
                {
                    if (!(name == "DevonWin" || name.StartsWith("DevonWin-"))) continue;
                    if (!(key.GetValue(name) as string ?? "").Contains("DevonWin")) continue; // only ours: the command still names the old exe
                    key.DeleteValue(name, false);
                    removed = true;
                }
            }
            return removed;
        }

        public static bool IsEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key?.GetValue(ValueName) != null;
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, "\"" + Process.GetCurrentProcess().MainModule.FileName + "\" --background");
                else key.DeleteValue(ValueName, false);
            }
        }
    }
}
