using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Anaquel
{
    /// <summary>Keeps the file list in step with the folder it shows (the list reads the folder once and does not watch it).</summary>
    public partial class MainWindow
    {
        FileSystemWatcher _viewWatcher;
        DispatcherTimer _viewRefreshTimer;

        void InitViewRefresh()
        {
            // Changes usually come in bursts (a copy, a sync): refreshing once the burst has settled avoids flicker
            _viewRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _viewRefreshTimer.Tick += (_, __) =>
            {
                _viewRefreshTimer.Stop();
                if (ListHost.Visibility == Visibility.Visible) { var refreshing = _list.RefreshAsync(); }
            };
            Closed += (_, __) => { _viewRefreshTimer.Stop(); DisposeViewWatcher(); };
        }

        /// <summary>Called when the list navigates: from now on, watch that folder.</summary>
        void WatchCurrentFolder(string folder)
        {
            DisposeViewWatcher();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                };
                watcher.Created += (_, __) => ScheduleViewRefresh();
                watcher.Deleted += (_, __) => ScheduleViewRefresh();
                watcher.Renamed += (_, __) => ScheduleViewRefresh();
                watcher.Changed += (_, __) => ScheduleViewRefresh();
                watcher.EnableRaisingEvents = true;
                _viewWatcher = watcher;
            }
            catch (Exception ex) { App.Log("WatchCurrentFolder " + folder, ex); } // e.g. a network share that cannot be watched
        }

        void DisposeViewWatcher()
        {
            var watcher = _viewWatcher;
            _viewWatcher = null;
            if (watcher == null) return;
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        // Raised on a thread-pool thread: hop to the UI thread and restart the settle timer
        void ScheduleViewRefresh() =>
            Dispatcher.BeginInvoke(new Action(() => { _viewRefreshTimer.Stop(); _viewRefreshTimer.Start(); }));
    }
}
