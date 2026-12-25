using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Anaquel
{
    public partial class MainWindow
    {
        enum PickerMode { Move, Copy, Go }


        ThreadKeyboardHook _keyboardHook;

        readonly FolderCatalog _catalog;
        bool _pickerOpen;
        string _navTarget = "";

        IEnumerable<string> Roots() => new[] { Config.InboxPath }.Concat(_config.Bases.Where(Directory.Exists));

        void InitShortcuts()
        {
            MoveButton.Click += (_, __) => RunPicker(PickerMode.Move);
            CopyButton.Click += (_, __) => RunPicker(PickerMode.Copy);
            GoButton.Click += (_, __) => RunPicker(PickerMode.Go);
            ConfigButton.Click += (_, __) => OpenSettings("general");
            AboutButton.Click += (_, __) => new AboutWindow { Owner = this }.ShowDialog();
            ManualButton.Click += (_, __) => OpenManual();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None) { OpenManual(); e.Handled = true; } };
            InitUndo();
            ApplyShortcutTooltips();

            // The Explorer view is a native window that keeps keyboard focus (and claims some combinations itself), so WPF key
            // events never see these shortcuts: a keyboard hook on this thread decides them first.
            _keyboardHook = new ThreadKeyboardHook(OnShortcutKey);
            Closed += (_, __) => _keyboardHook.Dispose();
        }

        AudioWindow _audioWindow;
        VerifyWindow _verifyWindow;

        void OpenVerify()
        {
            if (_verifyWindow != null) { _verifyWindow.Activate(); return; }
            _verifyWindow = new VerifyWindow(_config) { Owner = this };
            _verifyWindow.Closed += (_, __) => _verifyWindow = null;
            _verifyWindow.Show();
        }

        void OpenAudio()
        {
            if (_audioWindow != null) { _audioWindow.Activate(); return; }
            if (string.IsNullOrWhiteSpace(_config.Audio.InputFolder)) { OpenSettings("audio"); if (string.IsNullOrWhiteSpace(_config.Audio.InputFolder)) return; }
            _audioWindow = new AudioWindow(_config, _secrets, () => OpenSettings("audio")) { Owner = this };
            _audioWindow.Closed += (_, __) => _audioWindow = null;
            _audioWindow.Show();
        }

        LogWindow _logWindow;

        /// <summary>The blank preview (before a document is shown) follows the theme; documents keep their own colors.</summary>
        void ApplyPreviewBackground()
        {
            var dark = ThemeService.IsDark(_config.Theme);
            Preview.DefaultBackgroundColor = dark ? System.Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E) : System.Drawing.Color.White;
            // Pages that declare color-scheme (the text previews) follow the app theme instead of the Windows one
            if (Preview.CoreWebView2 != null)
                Preview.CoreWebView2.Profile.PreferredColorScheme = dark ? Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark : Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
        }

        /// <summary>Closes the app for real (tray and watcher included), asking first if audio is being processed.</summary>
        void QuitFromUser()
        {
            if (_audioWindow != null && _audioWindow.IsBusy &&
                MessageBox.Show(this, "Hay audios procesándose. ¿Salir de todos modos?", "Salir", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            ExitApp();
        }

        /// <summary>After the rename the old "start with Windows" entry points at a program that no longer exists: swap it for the new one.</summary>
        void MigrateStartupEntry()
        {
            if (!Config.IsDefaultDir) return;
            try { if (StartupRegistration.RemoveLegacyEntries()) StartupRegistration.Set(true); }
            catch (Exception ex) { App.Log("MigrateStartupEntry", ex); }
        }

        void OpenLog()
        {
            if (_logWindow != null) { _logWindow.Activate(); return; }
            _logWindow = new LogWindow { Owner = this };
            _logWindow.Closed += (_, __) => _logWindow = null;
            _logWindow.Show();
        }

        void OpenSettings(string tab)
        {
            // Our own global hotkey is released while the dialog is open, otherwise it would report itself as "taken by another program"
            _hotkey.Unregister();
            var feedsBefore = FeedSignature();
            var devonthinkBefore = DevonthinkSignature();
            var inboxBefore = Config.InboxPath;
            var dialog = new SettingsWindow(_config, _index, tab) { Owner = this };
            var accepted = dialog.ShowDialog() == true;
            if (accepted)
            {
                _config.Save();
                AppLog.Info("Configuración guardada (pestaña de entrada: " + tab + ")");
                try { StartupRegistration.Set(_config.StartWithWindows); }
                catch (Exception ex) { App.Log("StartupRegistration", ex); Status.Text = "No se pudo cambiar el inicio con Windows: " + ex.Message; }
                ApplyWatch();
                _web.Apply();
                ApplyPreviewBackground();
                if (!FileOps.SamePath(inboxBefore, Config.InboxPath))
                {
                    // The Inbox moved: the watcher delivers to the new one, the tree and the view follow
                    _watcher.SetInbox(Config.InboxPath);
                    _catalog.Refresh(Roots());
                    RefreshRoots();
                    GoTo(Config.InboxPath);
                }
                ApplyShortcutTooltips();
                if (feedsBefore != FeedSignature())
                {
                    // The feed list changed: rebuild the tree (the Feeds branch) and leave the feed view that may no longer exist
                    if (FeedPanel.Visibility == Visibility.Visible) ShowFolder();
                    _feedNode = null;
                    RefreshRoots();
                }
                if (devonthinkBefore != DevonthinkSignature())
                {
                    // Another Mac, token or set of databases: rebuild the branch and leave a list that may no longer be valid
                    if (InDevonthink) ShowFolder();
                    RefreshRoots();
                }
                RefreshProfileBox();
            }
            ApplyGlobalHotkey();
            if (accepted && !Status.Text.StartsWith("No se pudo")) Status.Text = "Configuración guardada.";
        }

        /// <summary>Called at startup and again whenever the settings window saves new keys.</summary>
        void ApplyShortcutTooltips()
        {
            QuitButton.ToolTip = "Salir de Anaquel del todo, no solo ocultarlo en la bandeja (" + _config.ShortcutKeys.Quit + ")";
            MoveButton.ToolTip = "Mover la selección a otra carpeta (" + _config.ShortcutKeys.Move + ")";
            CopyButton.ToolTip = "Copiar la selección a otra carpeta (" + _config.ShortcutKeys.Copy + ")";
            GoButton.ToolTip = "Ir a una carpeta (" + _config.ShortcutKeys.Go + ")";
            UpdateUndoButton();
        }

        static bool Matches(KeyChord chord, System.Windows.Forms.Keys key, System.Windows.Forms.Keys modifiers) =>
            chord != null && chord.IsValid && chord.KeyCode == key && chord.ModifierKeys == modifiers;

        bool OnShortcutKey(System.Windows.Forms.Keys key, bool repeat)
        {
            if (!IsActive || _pickerOpen) return false;

            var modifiers = System.Windows.Forms.Control.ModifierKeys;
            var keys = _config.ShortcutKeys;
            if (Matches(keys.Quit, key, modifiers))
            {
                if (!repeat) Dispatcher.BeginInvoke(new Action(QuitFromUser));
                return true;
            }
            if (Matches(keys.Undo, key, modifiers))
            {
                if (!repeat) Dispatcher.BeginInvoke(new Action(async () => await UndoLastAsync()));
                return true;
            }

            // Fixed, not configurable: Ctrl+Shift+I = the Inbox (the rail button)
            if (key == System.Windows.Forms.Keys.I && modifiers == (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Shift))
            {
                if (!repeat) Dispatcher.BeginInvoke(new Action(() => GoTo(Config.InboxPath)));
                return true;
            }

            PickerMode mode;
            if (Matches(keys.Move, key, modifiers)) mode = PickerMode.Move;
            else if (Matches(keys.Copy, key, modifiers)) mode = PickerMode.Copy;
            else if (Matches(keys.Go, key, modifiers)) mode = PickerMode.Go;
            else return false;

            if (!repeat) Dispatcher.BeginInvoke(new Action(() => RunPicker(mode))); // holding the keys must not stack dialogs
            return true;
        }

        /// <summary>What the move/copy commands act on: the checked results while searching, otherwise the Explorer selection.</summary>
        List<string> SelectedPaths()
        {
            try
            {
                // What DEVONthink lists is not a file of this computer: no file action may reach the folder hidden behind it
                if (InDevonthink) return new List<string>();
                if (ResultsPanel.Visibility == Visibility.Visible)
                    return Results.SelectedItems.Cast<HitItem>().Where(h => !h.Missing).Select(h => h.FullPath).ToList();

                return _list.SelectedPaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            }
            catch (Exception ex)
            {
                App.Log("SelectedPaths", ex);
                return new List<string>();
            }
        }

        async void RunPicker(PickerMode mode)
        {
            if (_pickerOpen) return;

            List<string> sources = null;
            if (mode != PickerMode.Go)
            {
                sources = SelectedPaths();
                if (sources.Count == 0)
                {
                    Status.Text = "Selecciona primero uno o más ficheros.";
                    return;
                }
            }

            // Cached folders show at once; a rescan keeps them current without making the dialog wait
            if (_catalog.Entries.Count == 0 || DateTime.UtcNow - _catalog.LastScanUtc > TimeSpan.FromSeconds(60))
                _catalog.Refresh(Roots());

            var verb = mode == PickerMode.Move ? "Mover" : mode == PickerMode.Copy ? "Copiar" : "Ir";
            var what = sources == null ? "" : sources.Count == 1 ? "«" + Path.GetFileName(sources[0]) + "»" : sources.Count + " elementos";
            var prompt = mode == PickerMode.Go ? "Ir a la carpeta…" : verb + " " + what + " a…";

            // Started before the dialog opens, so it is ready (or nearly) by the time the user has seen the list
            var suggestions = mode != PickerMode.Go && _config.SuggestFolders ? _index.SuggestFoldersAsync(_config, sources) : null;

            _pickerOpen = true;
            string destination;
            try
            {
                var dialog = new FolderPickerWindow(_catalog, _config, SaveConfigQuietly, verb + " — elegir carpeta", prompt, verb, suggestions) { Owner = this };
                destination = dialog.ShowDialog() == true ? dialog.SelectedPath : null;
            }
            finally { _pickerOpen = false; }

            if (destination == null) return;
            RememberDestination(destination);
            if (mode == PickerMode.Go) { GoTo(destination); return; }

            // "Move and next": remember where the moved items were so the one after them can be selected once they are gone
            var plan = mode == PickerMode.Move ? PlanAdvance(sources) : null;
            var moved = await Transfer(sources, destination, mode == PickerMode.Copy);
            if (plan != null && moved > 0) await AdvanceAsync(plan);
        }

        void SaveConfigQuietly()
        {
            try { _config.Save(); } catch (Exception ex) { App.Log("SaveConfig", ex); }
        }

        void RememberDestination(string path)
        {
            _config.RecentFolders.RemoveAll(p => FileOps.SamePath(p, path));
            _config.RecentFolders.Insert(0, path);
            if (_config.RecentFolders.Count > 8) _config.RecentFolders.RemoveRange(8, _config.RecentFolders.Count - 8);
            SaveConfigQuietly();
        }

        async Task<int> Transfer(List<string> sources, string destination, bool copy)
        {
            if (!Directory.Exists(destination)) { Status.Text = "La carpeta de destino ya no existe."; return 0; }
            Status.Text = (copy ? "Copiando " : "Moviendo ") + sources.Count + " elemento(s)…";

            var errors = new List<string>();
            var done = 0;
            var label = Path.GetFileName(destination.TrimEnd((char)92, (char)47));
            var entry = new UndoEntry { Copy = copy, DestinationLabel = label.Length > 0 ? label : destination };
            await Task.Run(() =>
            {
                foreach (var source in sources)
                {
                    try
                    {
                        var result = copy ? FileOps.Copy(source, destination) : FileOps.Move(source, destination);
                        if (!FileOps.SamePath(result, source)) entry.Items.Add(new KeyValuePair<string, string>(source, result)); // "already there" moves change nothing
                        App.Info((copy ? "Copiar: " : "Mover: ") + source + " → " + result);
                        done++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(Path.GetFileName(source) + ": " + ex.Message);
                        App.Log("Transfer " + source, ex);
                    }
                }
            });

            var verb = copy ? "Copiados" : "Movidos";
            var message = verb + " " + done + " elemento(s) a «" + (Path.GetFileName(destination.TrimEnd('\\', '/')).Length > 0 ? Path.GetFileName(destination.TrimEnd('\\', '/')) : destination) + "»";
            if (errors.Count > 0) message += " — " + errors.Count + " con error: " + errors[0];
            Status.Text = message;
            App.Info(message + " (" + destination + ")");

            // The tree caches subfolders: re-read the destination and the folders the items left
            RefreshTreeFolders(new[] { destination }.Concat(sources.Select(s => Path.GetDirectoryName(s.TrimEnd((char)92, (char)47)))).ToArray());

            if (!copy) RefreshResultsAvailability();
            if (entry.Items.Count > 0) PushUndo(entry);
            if (entry.Items.Count > 0) _ = IndexAfterTransferAsync(entry.Items.ToList(), !copy);
            return done;
        }

        /// <summary>Keeps the indexes current after a move or copy; runs in the background and never fails the transfer.</summary>
        async Task IndexAfterTransferAsync(List<KeyValuePair<string, string>> items, bool moved)
        {
            // Every move, rename and delete passes here: the remembered reading page of a PDF that leaves the Inbox is dropped, or follows a rename
            if (moved)
            {
                try { PdfPositions.Moved(items); } catch (Exception ex) { App.Log("PdfPositions.Moved", ex); }
                try { DocRelations.Moved(items); } catch (Exception ex) { App.Log("DocRelations.Moved", ex); }
            }
            try
            {
                var updated = await _index.UpdateAfterTransferAsync(items, moved);
                if (updated.Count > 0) Status.Text += " · indexado en " + string.Join(", ", updated);
            }
            catch (Exception ex) { App.Log("IndexAfterTransfer", ex); }
        }

        /// <summary>Opens a folder: unfolds and selects it in the tree, which also shows it in the file list.</summary>
        void GoTo(string folder)
        {
            if (!Directory.Exists(folder)) { Status.Text = "La carpeta ya no existe: " + folder; return; }
            _root = MostSpecificRoot(folder) ?? _root;
            ShowFolder();
            SelectInTree(folder);
            Navigate(folder); // when the tree already had it selected no selection event fires
        }

        void ShowFeedsRoot()
        {
            var node = (Tree.ItemsSource as IEnumerable<FolderNode>)?.FirstOrDefault(r => r.IsFeedRoot);
            if (node == null) { Status.Text = "No hay feeds configurados (Configuración › Feeds)."; return; }
            node.IsExpanded = true;
            node.IsSelected = true;
        }

        void SelectInTree(string folder)
        {
            var roots = Tree.ItemsSource as IEnumerable<FolderNode>;
            var node = roots?.FirstOrDefault(r => FileOps.IsSameOrInside(folder, r.FullPath));
            if (node == null) return;

            while (!FileOps.SamePath(node.FullPath, folder))
            {
                node.IsExpanded = true; // loads the children
                var next = node.Children.FirstOrDefault(c => c != null && FileOps.IsSameOrInside(folder, c.FullPath));
                if (next == null) break;
                node = next;
            }
            node.IsSelected = true;
        }

        void OnTreeItemSelected(object sender, RoutedEventArgs e)
        {
            // The event bubbles through every ancestor item; only the selected one should scroll into view
            if (ReferenceEquals(e.OriginalSource, sender)) ((TreeViewItem)sender).BringIntoView();
        }
    }
}
