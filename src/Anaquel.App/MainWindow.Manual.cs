using System.Windows;

namespace Anaquel
{
    /// <summary>The manual (F1 or the book button): one window, brought to the front if already open.</summary>
    public partial class MainWindow
    {
        ManualWindow _manualWindow;

        void OpenManual()
        {
            if (_manualWindow != null)
            {
                _manualWindow.Activate();
                if (_manualWindow.WindowState == WindowState.Minimized) _manualWindow.WindowState = WindowState.Normal;
                return;
            }

            _manualWindow = new ManualWindow { Owner = this };
            _manualWindow.Closed += (_, __) => _manualWindow = null;
            _manualWindow.Show();
        }
    }
}
