using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace Anaquel
{
    /// <summary>The application log, newest day first, following the file as it grows.</summary>
    internal sealed partial class LogWindow : Window
    {
        const int MaxLines = 3000;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string _lastShown = "";

        public LogWindow()
        {
            InitializeComponent();
            LoadFiles();

            RefreshButton.Click += (_, __) => Reload(true);
            FileBox.SelectionChanged += (_, __) => Reload(true);
            ProblemsBox.Click += (_, __) => Reload(true);
            CopyButton.Click += (_, __) => { try { Clipboard.SetText(LogBox.Text); InfoText.Text = "Copiado al portapapeles."; } catch (Exception ex) { InfoText.Text = ex.Message; } };
            FolderButton.Click += (_, __) =>
            {
                System.IO.Directory.CreateDirectory(AppLog.Folder);
                try { Process.Start("explorer.exe", "\"" + AppLog.Folder + "\""); } catch (Exception ex) { InfoText.Text = ex.Message; }
            };
            _timer.Tick += (_, __) => { if (FollowBox.IsChecked == true) Reload(false); };
            Loaded += (_, __) => { Reload(true); _timer.Start(); };
            Closed += (_, __) => _timer.Stop();
        }

        void LoadFiles()
        {
            var files = AppLog.Files();
            if (files.Count == 0) files.Add(AppLog.TodayFile);
            FileBox.ItemsSource = files.Select(Path.GetFileName).ToList();
            FileBox.SelectedIndex = 0;
        }

        void Reload(bool scrollToEnd)
        {
            var name = FileBox.SelectedItem as string;
            if (name == null) return;
            var path = Path.Combine(AppLog.Folder, name);
            if (!File.Exists(path)) { LogBox.Text = "(todavía no hay nada registrado)"; return; }

            var text = AppLog.Tail(path, MaxLines);
            if (ProblemsBox.IsChecked == true)
            {
                // A line starts with the time; the rest (stack traces) belongs to the entry above it
                var keep = false;
                var lines = text.Split('\n').Where(line =>
                {
                    if (line.Length > 24 && line[4] == '-' && line[10] == ' ') keep = line.Contains("[WRN]") || line.Contains("[ERR]");
                    return keep;
                });
                text = string.Join("\n", lines);
            }

            if (text == _lastShown && !scrollToEnd) return;
            _lastShown = text;
            LogBox.Text = text;
            if (scrollToEnd || FollowBox.IsChecked == true) LogBox.ScrollToEnd();
            InfoText.Text = path;
        }
    }
}
