using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Anaquel
{
    /// <summary>«Unir PDF»: the PDFs to join in the order they will have (move them up or down, drop one) and the name of the result. Enter joins, Escape cancels.</summary>
    internal sealed class MergePdfWindow : Window
    {
        readonly ListBox _list = new ListBox { MinHeight = 160, MaxHeight = 320 };
        readonly TextBox _name = new TextBox { Margin = new Thickness(0, 4, 0, 0) };
        readonly List<string> _paths;

        MergePdfWindow(IEnumerable<string> paths, string suggestedName)
        {
            _paths = paths.ToList();
            Title = "Unir PDF";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            var up = new Button { Content = "Subir", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 4, 0) };
            var down = new Button { Content = "Bajar", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 4, 0) };
            var remove = new Button { Content = "Quitar", Padding = new Thickness(12, 3, 12, 3) };
            up.Click += (_, __) => Move(-1);
            down.Click += (_, __) => Move(1);
            remove.Click += (_, __) => { var i = _list.SelectedIndex; if (i >= 0 && _paths.Count > 2) { _paths.RemoveAt(i); Fill(System.Math.Min(i, _paths.Count - 1)); } };

            var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 10) };
            tools.Children.Add(up); tools.Children.Add(down); tools.Children.Add(remove);

            var join = new Button { Content = "Unir", IsDefault = true, Padding = new Thickness(16, 3, 16, 3), Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(16, 3, 16, 3) };
            join.Click += (_, __) => { if (_name.Text.Trim().Length > 0) DialogResult = true; };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Children.Add(join); buttons.Children.Add(cancel);

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "Se unirán en este orden (el primero queda al principio):", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(_list);
            panel.Children.Add(tools);
            panel.Children.Add(new TextBlock { Text = "Nombre del PDF nuevo (se guarda en el Inbox):" });
            _name.Text = suggestedName;
            panel.Children.Add(_name);
            panel.Children.Add(buttons);
            Content = panel;

            Fill(0);
            Loaded += (_, __) => { _list.Focus(); };
        }

        void Fill(int select)
        {
            _list.Items.Clear();
            for (var i = 0; i < _paths.Count; i++) _list.Items.Add((i + 1) + ".  " + Path.GetFileName(_paths[i]));
            if (_paths.Count > 0) _list.SelectedIndex = select;
        }

        void Move(int delta)
        {
            var i = _list.SelectedIndex;
            var target = i + delta;
            if (i < 0 || target < 0 || target >= _paths.Count) return;
            var path = _paths[i];
            _paths.RemoveAt(i);
            _paths.Insert(target, path);
            Fill(target);
        }

        /// <summary>Shows the dialog; null when cancelled, otherwise the PDFs in the chosen order and the file name (without extension).</summary>
        public static (List<string> Paths, string Name)? Ask(Window owner, IEnumerable<string> paths, string suggestedName)
        {
            var window = new MergePdfWindow(paths, suggestedName) { Owner = owner };
            if (window.ShowDialog() != true) return null;
            return (window._paths, window._name.Text.Trim());
        }
    }
}
