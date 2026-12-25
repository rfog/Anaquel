using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Anaquel
{
    /// <summary>
    /// Keyboard hook for this thread only. It runs before any control, including the native Explorer view, can consume a key
    /// (that view claims some Ctrl+Shift combinations as its own commands), so app-wide shortcuts are decided here.
    /// </summary>
    internal sealed class ThreadKeyboardHook : IDisposable
    {
        const int WhKeyboard = 2;
        const long TransitionUp = 0x80000000, PreviousDown = 0x40000000;

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint threadId);

        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        readonly HookProc _proc; // kept in a field so the delegate is not collected while Windows holds it
        readonly Func<Keys, bool, bool> _onKeyDown;
        IntPtr _handle;

        /// <param name="onKeyDown">Receives the key and whether it is an auto-repeat; returns true to swallow the key.</param>
        public ThreadKeyboardHook(Func<Keys, bool, bool> onKeyDown)
        {
            _onKeyDown = onKeyDown;
            _proc = Callback;
            _handle = SetWindowsHookEx(WhKeyboard, _proc, IntPtr.Zero, GetCurrentThreadId());
            if (_handle == IntPtr.Zero) App.Log("ThreadKeyboardHook", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var flags = lParam.ToInt64();
                if ((flags & TransitionUp) == 0)
                {
                    try { if (_onKeyDown((Keys)(int)wParam, (flags & PreviousDown) != 0)) return (IntPtr)1; }
                    catch (Exception ex) { App.Log("ThreadKeyboardHook.Callback", ex); }
                }
            }
            return CallNextHookEx(_handle, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            UnhookWindowsHookEx(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
