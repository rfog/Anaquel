using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>Folder in the left tree. Children load on first expand so big cloud folders open instantly.</summary>
    internal sealed class FolderNode : INotifyPropertyChanged
    {
        bool _expanded, _loaded, _selected, _dropTarget;
        public string Name { get; }
        public string FullPath { get; }
        public ObservableCollection<FolderNode> Children { get; } = new ObservableCollection<FolderNode>();
        public event PropertyChangedEventHandler PropertyChanged;

        string _suffix = "";

        public FolderNode(string path, string displayName = null)
        {
            FullPath = path;
            var leaf = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            Name = displayName ?? (leaf.Length > 0 ? leaf : path);
            if (HasSubfolders()) Children.Add(null); // placeholder so the expander shows
        }

        // Feeds are "virtual" nodes: not folders on disk, so they never touch the file system
        FolderNode(string label, FeedSource feed, bool isFeedRoot)
        {
            FullPath = "feed:" + (feed?.Url ?? "");
            Name = label;
            Feed = feed;
            IsFeedRoot = isFeedRoot;
            _loaded = true;
        }

        /// <summary>The "Feeds" branch with one child per RSS source.</summary>
        public static FolderNode CreateFeedRoot(System.Collections.Generic.IEnumerable<FeedSource> sources)
        {
            var root = new FolderNode("Feeds", (FeedSource)null, true) { _expanded = true };
            foreach (var source in sources) root.Children.Add(new FolderNode(string.IsNullOrWhiteSpace(source.Name) ? source.Url : source.Name, source, false));
            return root;
        }

        FolderNode(string label, bool favoritesRoot)
        {
            FullPath = "favorites:";
            Name = label;
            IsFavoritesRoot = favoritesRoot;
            _loaded = true;
        }

        /// <summary>"Favoritos": a fixed branch under the Inbox holding the pinned folders (the same list the move dialog stars with Ctrl+D).</summary>
        public static FolderNode CreateFavoritesRoot(System.Collections.Generic.IEnumerable<string> paths)
        {
            var root = new FolderNode("Favoritos", true) { _expanded = true };
            foreach (var path in paths.Where(Directory.Exists)) root.Children.Add(new FolderNode(path) { IsFavoriteEntry = true });
            return root;
        }

        public static FolderNode CreateFavoriteEntry(string path) => new FolderNode(path) { IsFavoriteEntry = true };

        FolderNode(string label, SavedSearch saved, bool savedRoot)
        {
            FullPath = "saved:" + (saved?.Name ?? "");
            Name = label;
            Saved = saved;
            IsSavedRoot = savedRoot;
            _loaded = true;
        }

        /// <summary>"Búsquedas": stored queries that behave like smart folders.</summary>
        public static FolderNode CreateSavedRoot(System.Collections.Generic.IEnumerable<SavedSearch> searches)
        {
            var root = new FolderNode("Búsquedas", (SavedSearch)null, true) { _expanded = true };
            foreach (var s in searches) root.Children.Add(CreateSavedEntry(s));
            return root;
        }

        public static FolderNode CreateSavedEntry(SavedSearch s) => new FolderNode(s.Name, s, false);

        FolderNode(string label, DevonthinkGroup group)
        {
            FullPath = "devonthink:" + (group?.GroupUuid ?? "");
            Name = label;
            Devonthink = group;
            IsDevonthinkRoot = group == null;
            Children.Add(null); // read from the Mac when it is expanded
        }

        /// <summary>
        /// "DEVONthink": DEVONthink of the Mac over the network. Its children (databases, then groups) are read when a node is expanded, through
        /// <paramref name="load"/>, which fills <see cref="Children"/> (or leaves the placeholder back if it failed).
        /// </summary>
        public static FolderNode CreateDevonthinkRoot(Action<FolderNode> load) => new FolderNode("DEVONthink", (DevonthinkGroup)null) { LoadVirtual = load };

        public static FolderNode CreateDevonthinkGroup(DevonthinkGroup group, Action<FolderNode> load) => new FolderNode(group.Title, group) { LoadVirtual = load };

        /// <summary>A database or group of DEVONthink (null on the branch heading and everywhere else).</summary>
        public DevonthinkGroup Devonthink { get; }
        public bool IsDevonthinkRoot { get; }
        public bool IsDevonthinkNode => IsDevonthinkRoot || Devonthink != null;

        /// <summary>Loads the children of a node that is not a folder; null = the usual subfolders.</summary>
        Action<FolderNode> LoadVirtual { get; set; }

        /// <summary>Back to «not read»: the next expansion asks again (after an error, or to refresh).</summary>
        public void ResetVirtual()
        {
            _loaded = false;
            Children.Clear();
            Children.Add(null);
            if (_expanded) { _expanded = false; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); }
        }

        public SavedSearch Saved { get; }
        public bool IsSavedRoot { get; }
        public bool IsFavoritesRoot { get; }
        public bool IsFavoriteEntry { get; private set; }
        public FeedSource Feed { get; }
        public bool IsFeedRoot { get; }
        public bool IsVirtual => IsFeedRoot || Feed != null || IsFavoritesRoot || IsSavedRoot || Saved != null || IsDevonthinkNode;

        /// <summary>Material icon for the tree: Inbox, feeds, and folders (open when expanded).</summary>
        public string IconKind => IsDevonthinkRoot ? "Laptop" : Devonthink != null ? (Devonthink.IsDatabase ? "Database" : _expanded ? "FolderOpenOutline" : "FolderOutline") :
            Feed != null || IsFeedRoot ? "Rss" : IsFavoritesRoot ? "Star" : IsSavedRoot ? "FolderSearchOutline" : Saved != null ? "FolderSearch" : IsFavoriteEntry ? "FolderStar" : FileOps.SamePath(FullPath, Config.InboxPath) ? "Inbox" : _expanded ? "FolderOpen" : "Folder";

        /// <summary>Gray text after the name, e.g. the unread count of a feed.</summary>
        public string Suffix
        {
            get => _suffix;
            set
            {
                if (_suffix == value) return;
                _suffix = value ?? "";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Suffix)));
            }
        }

        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                if (value)
                {
                    if (LoadVirtual == null) Load();
                    else if (!_loaded) { _loaded = true; LoadVirtual(this); }
                }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconKind)));
            }
        }

        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        // WPF uses this as the item's accessible name (screen readers, UI automation)
        public override string ToString() => Name;

        /// <summary>Highlighted while a drag hovers over this folder.</summary>
        public bool IsDropTarget
        {
            get => _dropTarget;
            set
            {
                if (_dropTarget == value) return;
                _dropTarget = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDropTarget)));
            }
        }

        /// <summary>Re-reads the subfolders after files were moved in or out. Descendants collapse; this node keeps its expansion.</summary>
        public void Refresh()
        {
            var wasExpanded = _expanded;
            _loaded = false;
            Children.Clear();
            if (wasExpanded) { _expanded = false; IsExpanded = true; }
            else if (HasSubfolders()) Children.Add(null);
        }

        bool HasSubfolders()
        {
            try { return Directory.EnumerateDirectories(FullPath).Any(); } catch { return false; }
        }

        void Load()
        {
            if (_loaded) return;
            _loaded = true;
            Children.Clear();
            try
            {
                foreach (var d in Directory.EnumerateDirectories(FullPath).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                {
                    var attr = File.GetAttributes(d);
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    Children.Add(new FolderNode(d));
                }
            }
            catch { }
        }
    }
}
