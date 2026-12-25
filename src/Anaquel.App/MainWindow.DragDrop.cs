using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Anaquel
{
    public partial class MainWindow
    {
        Point _dragStart;
        FolderNode _dragNode;
        FolderNode _dropHighlight;

        void InitDragDrop()
        {
            // The tree is both a drop target (items dragged from the file list or from another folder) and a drag source (a folder
            // can be dropped on another folder). Clicking a folder selects it and shows it in the list, so dragging one into the
            // list itself would mean dropping it into itself: that direction is not supported, as in Windows' own navigation pane.
            Tree.PreviewMouseLeftButtonDown += (_, e) => { _dragStart = e.GetPosition(null); _dragNode = NodeOf(e.OriginalSource); };
            Tree.PreviewMouseLeftButtonUp += (_, __) => _dragNode = null;
            Tree.PreviewMouseMove += OnTreeMouseMove;
        }

        static FolderNode NodeOf(object source)
        {
            var d = source as DependencyObject;
            while (d != null && !(d is TreeViewItem))
                d = d is Visual || d is Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return (d as TreeViewItem)?.DataContext as FolderNode;
        }

        bool IsRootNode(FolderNode node) => (Tree.ItemsSource as IEnumerable<FolderNode>)?.Contains(node) == true;

        void OnTreeMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragNode == null) return;
            var delta = e.GetPosition(null) - _dragStart;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            var node = _dragNode;
            _dragNode = null;
            if (IsRootNode(node) || node.IsVirtual) return; // a base or the Inbox is not moved from here: it is a configured location

            var parent = Path.GetDirectoryName(node.FullPath.TrimEnd('\\', '/'));
            var data = new DataObject(DataFormats.FileDrop, new[] { node.FullPath });
            DragDropEffects effect;
            try { effect = DragDrop.DoDragDrop(Tree, data, DragDropEffects.Copy | DragDropEffects.Move); }
            finally { SetDropHighlight(null); }
            if (effect != DragDropEffects.None) RefreshTreeFolders(parent, _current); // whoever received it changed those folders
        }

        static string[] DropSources(DragEventArgs e) =>
            e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

        /// <summary>Windows' default: move within a volume, copy across volumes; Ctrl forces copy, Shift forces move.</summary>
        static DragDropEffects DropEffect(DragEventArgs e, string destination, string[] sources)
        {
            if (sources == null || sources.Length == 0) return DragDropEffects.None;
            if (sources.Any(s => Directory.Exists(s) && FileOps.IsSameOrInside(destination, s))) return DragDropEffects.None; // folder into itself

            var effect = (e.KeyStates & DragDropKeyStates.ControlKey) != 0 ? DragDropEffects.Copy
                : (e.KeyStates & DragDropKeyStates.ShiftKey) != 0 ? DragDropEffects.Move
                : string.Equals(Path.GetPathRoot(sources[0]), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase)
                    ? DragDropEffects.Move : DragDropEffects.Copy;

            if ((e.AllowedEffects & effect) == 0)
                effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                       : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.None;

            // Moving items into the folder they are already in does nothing
            if (effect == DragDropEffects.Move &&
                sources.All(s => FileOps.SamePath(Path.GetDirectoryName(s.TrimEnd('\\', '/')) ?? "", destination)))
                return DragDropEffects.None;
            return effect;
        }

        void SetDropHighlight(FolderNode node)
        {
            if (ReferenceEquals(_dropHighlight, node)) return;
            if (_dropHighlight != null) _dropHighlight.IsDropTarget = false;
            _dropHighlight = node;
            if (node != null) node.IsDropTarget = true;
        }

        void OnTreeDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true; // the event bubbles through every ancestor item; the innermost one decides
            var node = (sender as FrameworkElement)?.DataContext as FolderNode;
            var effect = node == null || node.IsVirtual ? DragDropEffects.None : DropEffect(e, node.FullPath, DropSources(e));
            e.Effects = effect;
            SetDropHighlight(effect == DragDropEffects.None ? null : node);
        }

        void OnTreeDragLeave(object sender, DragEventArgs e) => SetDropHighlight(null);

        void OnTreeDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            SetDropHighlight(null);
            var node = (sender as FrameworkElement)?.DataContext as FolderNode;
            var sources = DropSources(e);
            var effect = node == null || node.IsVirtual ? DragDropEffects.None : DropEffect(e, node.FullPath, sources);

            // The copy or move is done here, so the source is told nothing happened and never deletes the originals itself
            e.Effects = DragDropEffects.None;
            if (effect == DragDropEffects.None) return;
            var task = Transfer(sources.ToList(), node.FullPath, effect == DragDropEffects.Copy);
        }

        /// <summary>The tree caches subfolders; re-read the folders whose content just changed.</summary>
        void RefreshTreeFolders(params string[] folders)
        {
            foreach (var folder in folders.Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase))
                FindLoadedNode(folder)?.Refresh();
        }

        FolderNode FindLoadedNode(string folder)
        {
            var node = (Tree.ItemsSource as IEnumerable<FolderNode>)?.FirstOrDefault(r => FileOps.IsSameOrInside(folder, r.FullPath));
            while (node != null && !FileOps.SamePath(node.FullPath, folder))
                node = node.Children.FirstOrDefault(c => c != null && FileOps.IsSameOrInside(folder, c.FullPath));
            return node;
        }
    }
}
