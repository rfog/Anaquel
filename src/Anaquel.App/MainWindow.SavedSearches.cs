using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Anaquel
{
    /// <summary>"Búsquedas": stored queries in the tree. Selecting one runs it again, so its results are always current.</summary>
    public partial class MainWindow
    {
        FolderNode _savedNode;

        void SaveCurrentSearch()
        {
            var query = SearchBox.Text.Trim();
            if (query.Length == 0) { Status.Text = "Escribe primero la búsqueda que quieres guardar."; return; }

            var onlyBase = SearchScope != ScopeAll && _root != null ? _root : "";
            var onlyFolder = SearchScope == ScopeFolder && onlyBase.Length > 0 && FolderPrefixOf(_root, _current) != null ? _current : "";
            var name = PromptWindow.Ask(this, "Guardar búsqueda", "Nombre de la búsqueda", query);
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();

            var existing = _config.SavedSearches.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase));
            if (existing != null) { existing.Query = query; existing.Base = onlyBase; existing.Folder = onlyFolder; }
            else _config.SavedSearches.Add(new SavedSearch { Name = name, Query = query, Base = onlyBase, Folder = onlyFolder });
            AppLog.Info("Búsqueda guardada «" + name + "»: " + query + (onlyBase.Length > 0 ? " [solo " + onlyBase + "]" : ""));
            SaveConfigQuietly();
            RebuildSavedSearches();
            Status.Text = "Búsqueda guardada en «Búsquedas» como «" + name + "».";
        }

        void RebuildSavedSearches()
        {
            if (_savedNode == null) return;
            _savedNode.Children.Clear();
            foreach (var s in _config.SavedSearches) _savedNode.Children.Add(FolderNode.CreateSavedEntry(s));
        }

        void RunSavedSearch(SavedSearch saved)
        {
            _root = null;
            SearchBox.Text = saved.Query;
            SearchScopeBox.SelectedIndex = ScopeAll;
            AppLog.Info("Búsqueda guardada «" + saved.Name + "»");
            RunSearch(string.IsNullOrEmpty(saved.Base) ? null : saved.Base, string.IsNullOrEmpty(saved.Folder) ? null : saved.Folder);
        }

        void RenameSavedSearch(SavedSearch saved)
        {
            var name = PromptWindow.Ask(this, "Renombrar búsqueda", "Nuevo nombre", saved.Name);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == saved.Name) return;
            saved.Name = name.Trim();
            SaveConfigQuietly();
            RebuildSavedSearches();
        }

        void RemoveSavedSearch(SavedSearch saved)
        {
            _config.SavedSearches.Remove(saved);
            AppLog.Info("Búsqueda guardada quitada: «" + saved.Name + "»");
            SaveConfigQuietly();
            RebuildSavedSearches();
            Status.Text = "Búsqueda «" + saved.Name + "» quitada.";
        }
    }

    /// <summary>One-line text prompt.</summary>
    internal sealed class PromptWindow : Window
    {
        readonly TextBox _box = new TextBox { Margin = new Thickness(0, 6, 0, 12) };

        PromptWindow(string title, string label, string value, int selectLength)
        {
            Title = title;
            Width = 420;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            _box.Text = value;
            var ok = new Button { Content = "Aceptar", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 4, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
            ok.Click += (_, __) => DialogResult = true;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = label });
            panel.Children.Add(_box);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (_, __) =>
            {
                _box.Focus();
                if (selectLength >= 0 && selectLength <= value.Length) _box.Select(0, selectLength); else _box.SelectAll();
            };
        }

        /// <param name="selectLength">How many leading characters start selected (a file's name without its extension); negative = all.</param>
        public static string Ask(Window owner, string title, string label, string value, int selectLength = -1)
        {
            var window = new PromptWindow(title, label, value, selectLength) { Owner = owner };
            return window.ShowDialog() == true ? window._box.Text : null;
        }
    }
}
