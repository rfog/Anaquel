using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Anaquel
{
    /// <summary>
    /// Tells whether another program already owns a system-wide hotkey. Windows hands such a combination to its owner and never
    /// delivers it to the focused window, so a shortcut inside this app would silently never fire.
    /// </summary>
    internal static class HotkeyProbe
    {
        const int ErrorHotkeyAlreadyRegistered = 1409;
        const uint ModAlt = 1, ModControl = 2, ModShift = 4;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public static bool IsTaken(Keys modifiers, Keys key)
        {
            uint mod = 0;
            if ((modifiers & Keys.Alt) != 0) mod |= ModAlt;
            if ((modifiers & Keys.Control) != 0) mod |= ModControl;
            if ((modifiers & Keys.Shift) != 0) mod |= ModShift;
            if (mod == 0 || key == Keys.None) return false;

            const int id = 0x5157;
            if (RegisterHotKey(IntPtr.Zero, id, mod, (uint)(key & Keys.KeyCode)))
            {
                UnregisterHotKey(IntPtr.Zero, id);
                return false;
            }
            return Marshal.GetLastWin32Error() == ErrorHotkeyAlreadyRegistered;
        }
    }
}
