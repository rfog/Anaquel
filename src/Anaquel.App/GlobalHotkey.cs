using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Interop;

namespace Anaquel
{
    /// <summary>
    /// One system-wide hotkey, received by a message-only window so it keeps working while the main window is hidden in the tray.
    /// </summary>
    internal sealed class GlobalHotkey : IDisposable
    {
        const int WmHotkey = 0x0312, HotkeyId = 0x4457, ModNoRepeat = 0x4000;
        const uint ModAlt = 1, ModControl = 2, ModShift = 4;
        static readonly IntPtr HwndMessage = new IntPtr(-3);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        readonly HwndSource _source;
        bool _registered;

        public event Action Pressed;

        public GlobalHotkey()
        {
            _source = new HwndSource(new HwndSourceParameters("AnaquelHotkey") { ParentWindow = HwndMessage, WindowStyle = 0, Width = 0, Height = 0 });
            _source.AddHook(Hook);
        }

        /// <summary>False when another program already owns the combination (Windows then never reports it to this app).</summary>
        public bool Register(Keys modifiers, Keys key)
        {
            Unregister();
            uint mod = ModNoRepeat;
            if ((modifiers & Keys.Alt) != 0) mod |= ModAlt;
            if ((modifiers & Keys.Control) != 0) mod |= ModControl;
            if ((modifiers & Keys.Shift) != 0) mod |= ModShift;
            _registered = RegisterHotKey(_source.Handle, HotkeyId, mod, (uint)(key & Keys.KeyCode));
            return _registered;
        }

        public void Unregister()
        {
            if (!_registered) return;
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }

        IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                Pressed?.Invoke();
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            Unregister();
            _source.RemoveHook(Hook);
            _source.Dispose();
        }
    }
}
