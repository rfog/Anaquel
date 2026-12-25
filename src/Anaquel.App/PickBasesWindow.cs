using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Anaquel
{
    /// <summary>Choose which bases to read the annotations of (a whole library can take hours the first time, so the big ones can be left out).</summary>
    internal sealed class PickBasesWindow : Window
    {
        readonly List<CheckBox> _boxes = new List<CheckBox>();

        PickBasesWindow(IEnumerable<string> bases, ICollection<string> chosen)
        {
            Title = "Bases cuyas anotaciones leer";
            Width = 560;
            Height = 420;
            MinWidth = 380;
            MinHeight = 260;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(10) };
            foreach (var path in bases)
            {
                var box = new CheckBox { Content = path, Tag = path, IsChecked = chosen.Any(c => FileOps.SamePath(c, path)), Margin = new Thickness(0, 3, 0, 3), IsEnabled = Directory.Exists(path) };
                if (!box.IsEnabled) box.ToolTip = "Esta carpeta no está disponible en este equipo.";
                _boxes.Add(box);
                panel.Children.Add(box);
            }

            var ok = new Button { Content = "Leer estas", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += (_, __) => DialogResult = true;
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var hint = new TextBlock
            {
                Text = "Marca las bases que quieres incluir. Leer los PDF tarda (más de un segundo por PDF la primera vez): las bases enormes de referencia suelen llevar pocas anotaciones y se pueden dejar fuera.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = System.Windows.Media.Brushes.Gray,
                Margin = new Thickness(10, 10, 10, 0)
            };

            var root = new DockPanel();
            DockPanel.SetDock(hint, Dock.Top);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(hint);
            root.Children.Add(buttons);
            root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
        }

        /// <returns>The chosen bases, or null when cancelled.</returns>
        public static List<string> Ask(Window owner, IEnumerable<string> bases, ICollection<string> chosen)
        {
            var window = new PickBasesWindow(bases, chosen) { Owner = owner };
            return window.ShowDialog() == true
                ? window._boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList()
                : null;
        }
    }
}
