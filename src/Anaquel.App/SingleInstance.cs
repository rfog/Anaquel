using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Anaquel
{
    /// <summary>
    /// Only one Anaquel per data folder: a second launch asks the first to show itself (or to quit) and ends. The names include a
    /// hash of the data folder, so an instance running on test data never mixes with the real one.
    /// </summary>
    internal sealed class SingleInstance : IDisposable
    {
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

        readonly Mutex _mutex;
        readonly EventWaitHandle _show;
        readonly EventWaitHandle _quit;

        public bool IsFirst { get; }

        public static string LinkFile => System.IO.Path.Combine(Config.Dir, "open-link.txt");

        public SingleInstance()
        {
            var suffix = Config.Suffix;
            _mutex = new Mutex(true, "Anaquel-" + suffix, out var created);
            IsFirst = created;
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, "Anaquel-show-" + suffix);
            _quit = new EventWaitHandle(false, EventResetMode.AutoReset, "Anaquel-quit-" + suffix);
        }

        /// <summary>From a second launch: wake up the running instance (and let it take the foreground) or ask it to exit.</summary>
        public void SignalRunning(bool quit, string link = null)
        {
            // The running instance reads the link from this file when it wakes up (an event carries no data)
            if (!quit && link != null)
            {
                try { System.IO.File.WriteAllText(LinkFile, link); }
                catch (System.IO.IOException) { }
            }
            AllowSetForegroundWindow(-1); // ASFW_ANY: this process was just started by the user, so it may hand the foreground over
            (quit ? _quit : _show).Set();
        }

        public void Listen(Action onShow, Action onQuit)
        {
            var thread = new Thread(() =>
            {
                var handles = new WaitHandle[] { _show, _quit };
                while (true)
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index == 0) onShow(); else onQuit();
                }
            }) { IsBackground = true, Name = "Anaquel single instance" };
            thread.Start();
        }

        public void Dispose()
        {
            if (IsFirst) { try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } }
            _mutex.Dispose();
        }
    }
}
