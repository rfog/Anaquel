using System;
using System.IO;
using System.Linq;

namespace Anaquel
{
    /// <summary>Where the search box looks: everything, the base being browsed, the folder being browsed (and its subfolders), or just what is selected.</summary>
    public partial class MainWindow
    {
        const int ScopeAll = 0, ScopeBase = 1, ScopeFolder = 2, ScopeSelection = 3;

        int SearchScope => Math.Max(0, SearchScopeBox.SelectedIndex);

        /// <summary>The innermost base (or the Inbox) that contains the path: bases can be nested, and the first one in the list is not the right one.</summary>
        string MostSpecificRoot(string path) =>
            new[] { Config.InboxPath }.Concat(_config.Bases).Where(r => !string.IsNullOrEmpty(r) && IsInside(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();

        /// <summary>The base a tree node belongs to: the top-level branch it hangs from, so browsing Libros keeps Libros even when another base lies inside it.</summary>
        string RootForNode(FolderNode node)
        {
            var roots = (Tree.ItemsSource as System.Collections.Generic.IEnumerable<FolderNode>) ?? Enumerable.Empty<FolderNode>();
            foreach (var top in roots)
                if (!top.IsVirtual && (ReferenceEquals(top, node) || HasDescendant(top, node))) return top.FullPath;
            return MostSpecificRoot(node.FullPath); // a favorite or a node outside the branches
        }

        static bool HasDescendant(FolderNode parent, FolderNode target) =>
            parent.Children.Any(c => c != null && (ReferenceEquals(c, target) || HasDescendant(c, target)));

        /// <summary>The open folder relative to its base with forward slashes, or null when the whole base is meant.</summary>
        string FolderPrefixOf(string root, string folder)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(folder) || FileOps.SamePath(root, folder) || !IsInside(folder, root)) return null;
            return folder.Substring(root.TrimEnd((char)92).Length).Trim((char)92, (char)47).Replace((char)92, (char)47);
        }
    }
}