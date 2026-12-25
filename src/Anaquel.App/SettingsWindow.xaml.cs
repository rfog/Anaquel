using System;
using System.Linq;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    /// <summary>
    /// Watched folder, shortcuts and indexes in one place. The first two are applied with "Aceptar"; the indexes tab acts at once.
    /// </summary>
    internal sealed partial class SettingsWindow : Window
    {
        const string ConflictText = "Otro programa ya usa esta combinación en todo el sistema: no llegará a Anaquel.";

        readonly Config _config;
        string _watch;
        string _cacheFolder = "";
        string _indexFolder; // "" = default location
        IndexService _service;
        KeyChord _move, _copy, _go, _undo, _quit, _hotkey, _capture, _shot;
        SearchSettings _pendingLimits;

        public SettingsWindow(Config config, IndexService service, string startTab)
        {
            InitializeComponent();
            _config = config;
            _service = service;
            _indexFolder = config.IndexFolder ?? "";
            _watch = config.WatchFolder ?? "";
            _cacheFolder = config.CacheFolder ?? "";
            CacheChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta de caché: recibe una copia de lo que genera la aplicación", SelectedPath = _cacheFolder };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                _cacheFolder = dialog.SelectedPath.TrimEnd('\\', '/');
                CacheBox.Text = _cacheFolder;
            };
            CacheClearButton.Click += (_, __) => { _cacheFolder = ""; CacheBox.Text = "(desactivada)"; };
            CacheBox.Text = _cacheFolder.Length == 0 ? "(desactivada)" : _cacheFolder;
            _move = Clone(config.ShortcutKeys.Move);
            _copy = Clone(config.ShortcutKeys.Copy);
            _go = Clone(config.ShortcutKeys.Go);
            _undo = Clone(config.ShortcutKeys.Undo);
            _quit = Clone(config.ShortcutKeys.Quit);
            _hotkey = Clone(config.GlobalHotkey);
            _capture = Clone(config.CaptureHotkey);
            _shot = Clone(config.ScreenshotHotkey);

            CloseToTrayBox.IsChecked = config.CloseToTray;
            SuggestBox.IsChecked = config.SuggestFolders;
            try { StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled(); }
            catch (Exception ex) { App.Log("StartupRegistration.IsEnabled", ex); StartWithWindowsBox.IsChecked = config.StartWithWindows; }

            IndexesPanelControl.Initialize(config, service);
            InitFeedsTab();
            InitMarkdownTab();
            InitAiTab();
            InitAudioTab();
            InitInboxControls();
            InitRulesTab();
            InitOcrTab();
            InitSyncTab();
            InitWebTab();
            InitDevonthinkTab();
            InitLimitsTab();
            InitInboxControls();
            InitThemeTab();
            ShowWatch();
            ShowKeys();

            ShowIndexFolder();
            IndexFolderChooseButton.Click += (_, __) => ChooseIndexFolder();
            IndexFolderDefaultButton.Click += (_, __) => { _indexFolder = ""; ShowIndexFolder(); };
            MoveYesButton.Click += async (_, __) => await MoveIndexesThenCommit();
            MoveNoButton.Click += (_, __) => Commit();
            MoveBackButton.Click += (_, __) => MovePrompt.Visibility = Visibility.Collapsed;

            ChooseWatchButton.Click += (_, __) => ChooseWatch();
            ClearWatchButton.Click += (_, __) => { _watch = ""; ShowWatch(); };
            ResetKeysButton.Click += (_, __) =>
            {
                var defaults = new ShortcutKeys();
                _move = defaults.Move; _copy = defaults.Copy; _go = defaults.Go; _undo = defaults.Undo; _quit = defaults.Quit;
                _hotkey = new Config().GlobalHotkey;
                _capture = new Config().CaptureHotkey;
                _shot = new Config().ScreenshotHotkey;
                ShowKeys();
            };

            HookCapture(MoveBox, () => _move, c => _move = c);
            HookCapture(CopyBox, () => _copy, c => _copy = c);
            HookCapture(GoBox, () => _go, c => _go = c);
            HookCapture(UndoBox, () => _undo, c => _undo = c);
            HookCapture(QuitBox, () => _quit, c => _quit = c);
            HookCapture(HotkeyBox, () => _hotkey, c => _hotkey = c);
            HookCapture(CaptureBox, () => _capture, c => _capture = c);
            HookCapture(ShotBox, () => _shot, c => _shot = c);

            OkButton.Click += (_, __) => Accept();
            Closing += OnClosing;
            Tabs.SelectedItem = startTab == "keys" ? KeysTab : startTab == "indexes" ? IndexesTab : startTab == "general" ? GeneralTab : startTab == "feeds" ? FeedsTab : startTab == "ai" ? AiTab : startTab == "audio" ? AudioTab : startTab == "theme" ? ThemeTab : startTab == "search" ? SearchTab : startTab == "rules" ? RulesTab : startTab == "ocr" ? OcrTab : startTab == "sync" ? SyncTab : startTab == "web" ? WebTab : startTab == "devonthink" ? DevonthinkTab : GeneralTab;
        }

        static KeyChord Clone(KeyChord c) => new KeyChord { Modifiers = c?.Modifiers ?? "", Key = c?.Key ?? "" };

        void ShowWatch()
        {
            WatchBox.Text = _watch;
            WatchHint.Text = _watch.Length == 0 ? "Ninguna carpeta se vigila ahora." : "";
            ClearWatchButton.IsEnabled = _watch.Length > 0;
        }

        void ChooseWatch()
        {
            var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta cuyo contenido se moverá al inbox", SelectedPath = _watch };
            if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
            var path = dialog.SelectedPath.TrimEnd('\\', '/');
            var error = InboxWatcher.Validate(path, Config.InboxPath);
            if (error != null) { MessageBox.Show(this, error, "Carpeta monitorizada"); return; }
            _watch = path;
            ShowWatch();
        }

        void ShowKeys()
        {
            MoveBox.Text = _move.ToString();
            CopyBox.Text = _copy.ToString();
            GoBox.Text = _go.ToString();
            UndoBox.Text = _undo.ToString();
            QuitBox.Text = _quit.ToString();
            MoveWarn.Text = Conflict(_move);
            CopyWarn.Text = Conflict(_copy);
            GoWarn.Text = Conflict(_go);
            UndoWarn.Text = Conflict(_undo);
            QuitWarn.Text = Conflict(_quit);
            HotkeyBox.Text = _hotkey.ToString();
            HotkeyWarn.Text = Conflict(_hotkey);
            CaptureBox.Text = _capture.ToString();
            CaptureWarn.Text = Conflict(_capture);
            ShotBox.Text = _shot.ToString();
            ShotWarn.Text = Conflict(_shot);
        }

        static string Conflict(KeyChord chord) =>
            chord.IsValid && HotkeyProbe.IsTaken(chord.ModifierKeys, chord.KeyCode) ? ConflictText : "";

        /// <summary>Makes a read-only box record the combination pressed in it instead of typed text.</summary>
        void HookCapture(TextBox box, Func<KeyChord> get, Action<KeyChord> set)
        {
            box.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab || key == Key.Escape || key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) return; // normal navigation

                e.Handled = true;
                if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift ||
                    key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin ||
                    key == Key.ImeProcessed || key == Key.DeadCharProcessed || key == Key.None) return;

                var modifiers = Forms.Keys.None;
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) modifiers |= Forms.Keys.Control;
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) modifiers |= Forms.Keys.Shift;
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) modifiers |= Forms.Keys.Alt;
                if (modifiers == Forms.Keys.None)
                {
                    box.Text = "Añade Ctrl, Mayús o Alt";
                    return;
                }

                set(new KeyChord(modifiers, (Forms.Keys)KeyInterop.VirtualKeyFromKey(key)));
                ShowKeys();
            };
            box.GotKeyboardFocus += (_, __) => box.SelectAll();
            box.LostKeyboardFocus += (_, __) => ShowKeys();
        }

        void Accept()
        {
            var chords = new[] { _move, _copy, _go, _undo, _quit };
            foreach (var chord in chords)
            {
                if (!chord.IsValid) { MessageBox.Show(this, "Hay un atajo sin combinación válida.", "Atajos"); Tabs.SelectedItem = KeysTab; return; }
            }
            if (chords.Select(c => c.ToString()).Distinct().Count() < chords.Length)
            {
                MessageBox.Show(this, "Dos acciones usan la misma combinación.", "Atajos");
                Tabs.SelectedItem = KeysTab;
                return;
            }

            if (!_hotkey.IsValid)
            {
                MessageBox.Show(this, "El atajo global no tiene una combinación válida.", "General");
                Tabs.SelectedItem = GeneralTab;
                return;
            }
            if (chords.Any(c => c.ToString() == _hotkey.ToString()))
            {
                MessageBox.Show(this, "El atajo global coincide con uno de los atajos de mover, copiar o ir.", "General");
                Tabs.SelectedItem = GeneralTab;
                return;
            }

            var global = new[] { _hotkey, _capture, _shot };
            if (global.Any(c => !c.IsValid))
            {
                MessageBox.Show(this, "Un atajo global (panel, captura rápida o captura de pantalla) no tiene una combinación válida.", "Atajos");
                Tabs.SelectedItem = KeysTab;
                return;
            }
            if (global.Select(c => c.ToString()).Concat(chords.Select(c => c.ToString())).GroupBy(x => x).Any(g => g.Count() > 1))
            {
                MessageBox.Show(this, "Hay dos atajos con la misma combinación (los globales no pueden coincidir con otros).", "Atajos");
                Tabs.SelectedItem = KeysTab;
                return;
            }

            if (!ApplyInboxChange()) return;

            if (_processedFolder.Length > 0 && FileOps.SamePath(_processedFolder, _audioFolder))
            {
                MessageBox.Show(this, "La carpeta de audio procesado no puede ser la misma que la de entrada.", "Audio");
                Tabs.SelectedItem = AudioTab;
                return;
            }
            if (!ValidateRules()) return;
            if (!ValidateOcr()) return;
            if (!ValidateSync()) return;
            if (!ValidateWeb()) return;
            if (!TryReadLimits(out var newLimits)) return;
            _pendingLimits = newLimits;
            if (!ApplyInboxChange()) return;

            // Changing the index store with indexes already in the old one: ask whether to bring them along (no re-index needed)
            var oldFolder = IndexService.Effective(_config.IndexFolder);
            var newFolder = IndexService.Effective(_indexFolder);
            if (!FileOps.SamePath(oldFolder, newFolder))
            {
                if (IndexesPanelControl.IsRunning)
                {
                    MessageBox.Show(this, "Espera a que termine la actualización de índices antes de cambiar su carpeta.", "Índices");
                    Tabs.SelectedItem = IndexesTab;
                    return;
                }
                var existing = IndexStorage.IndexFolders(oldFolder);
                if (existing.Count > 0)
                {
                    MoveText.Text = "Hay " + existing.Count + " índice(s) en la carpeta actual (" + IndexStorage.FormatSize(IndexStorage.SizeOf(existing)) +
                                    "). Si los mueves a «" + newFolder + "» seguirán funcionando tal cual, sin reindexar. Si no los mueves, los de la carpeta nueva empezarán de cero y tendrás que reindexar.";
                    MovePrompt.Visibility = Visibility.Visible;
                    Tabs.SelectedItem = IndexesTab;
                    return;
                }
            }
            Commit();
        }

        /// <summary>Copies the dialog's values into the configuration and closes it.</summary>
        void Commit()
        {
            CommitRules();
            CommitOcr();
            CommitOnlineFiles();
            CommitWeb();
            CommitDevonthink();
            CommitSync();
            if (_pendingLimits != null) { _config.Search = _pendingLimits; ApplyLimits(_pendingLimits); }
            _config.CloseToTray = CloseToTrayBox.IsChecked == true;
            _config.SuggestFolders = SuggestBox.IsChecked == true;
            _config.StartWithWindows = StartWithWindowsBox.IsChecked == true;
            _config.GlobalHotkey = _hotkey;
            _config.CaptureHotkey = _capture;
            _config.ScreenshotHotkey = _shot;
            _config.WatchFolder = _watch;
            _config.CacheFolder = _cacheFolder;
            _config.IndexFolder = _indexFolder;
            _config.FeedSources = _feedSources.ToList();
            CommitAi();
            CommitAudio();
            CommitTheme();
            CommitMarkdown();
            _config.FeedPdfFolder = _feedPdfFolder;
            _config.FeedCustomCss = _feedCss;
            _config.FeedOldestFirst = FeedOldestBox.IsChecked == true;
            _config.FeedAutoReadOnNext = FeedAutoReadBox.IsChecked == true;
            _config.ShortcutKeys.Move = _move;
            _config.ShortcutKeys.Copy = _copy;
            _config.ShortcutKeys.Go = _go;
            _config.ShortcutKeys.Undo = _undo;
            _config.ShortcutKeys.Quit = _quit;
            DialogResult = true;
        }

        async System.Threading.Tasks.Task MoveIndexesThenCommit()
        {
            var from = IndexService.Effective(_config.IndexFolder);
            var to = IndexService.Effective(_indexFolder);
            MovePrompt.Visibility = Visibility.Collapsed;
            IsEnabled = false;
            BusyText.Visibility = Visibility.Visible;
            BusyText.Text = "Moviendo los índices… (puede tardar si cambian de disco)";
            try
            {
                var progress = new Progress<string>(m => BusyText.Text = m);
                var moved = await IndexStorage.MoveAsync(from, to, progress, System.Threading.CancellationToken.None);
                App.Info("Índices movidos (" + moved + ") de " + from + " a " + to);
                Commit();
            }
            catch (Exception ex)
            {
                App.Log("MoveIndexes", ex);
                IsEnabled = true;
                BusyText.Text = "No se pudieron mover los índices: " + ex.Message + " Los que no se movieron siguen en la carpeta anterior.";
            }
            finally { IsEnabled = true; }
        }

        void ShowIndexFolder()
        {
            var effective = IndexService.Effective(_indexFolder);
            IndexFolderBox.Text = effective + (_indexFolder.Length == 0 ? "  (por defecto)" : "");
            IndexFolderWarn.Text = IndexStorage.LooksSynchronized(effective)
                ? "Parece una carpeta sincronizada por un cliente de la nube: los ficheros de índice cambian sin parar y darían conflictos. Mejor un disco local."
                : "";

            IndexFolderInfo.Text = "Calculando…";
            var folders = IndexStorage.IndexFolders(IndexService.Effective(_config.IndexFolder));
            System.Threading.Tasks.Task.Run(() => IndexStorage.SizeOf(folders)).ContinueWith(t =>
            {
                var free = IndexStorage.FreeSpace(effective);
                IndexFolderInfo.Text = "Los índices actuales ocupan " + IndexStorage.FormatSize(t.Result) + " (" + folders.Count + ")" +
                                       (free.HasValue ? " · libre en la unidad de la carpeta elegida: " + IndexStorage.FormatSize(free.Value) : "");
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ChooseIndexFolder()
        {
            // Test seam: with an isolated data folder (ANAQUEL_DATA) the folder can be supplied instead of shown in the system dialog,
            // which automation cannot drive. It is ignored on the real profile.
            var forced = Config.IsDefaultDir ? null : Environment.GetEnvironmentVariable("ANAQUEL_TEST_INDEX_FOLDER");
            string path;
            if (!string.IsNullOrEmpty(forced)) path = forced;
            else
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta donde guardar los índices de búsqueda", SelectedPath = IndexService.Effective(_indexFolder) };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                path = dialog.SelectedPath.TrimEnd('\\', '/');
            }
            var roots = new[] { Config.InboxPath }.Concat(_config.Bases);
            var error = IndexStorage.Validate(path, IndexService.Effective(_config.IndexFolder), roots);
            if (error != null) { MessageBox.Show(this, error, "Almacén de índices"); return; }
            _indexFolder = FileOps.SamePath(path, IndexService.DefaultStorageFolder) ? "" : path;
            ShowIndexFolder();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (!IndexesPanelControl.IsRunning) return;
            if (MessageBox.Show(this, "Hay una actualización de índices en curso. ¿Cancelarla y cerrar?", "Configuración", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            IndexesPanelControl.RequestCancel();
        }
    }
}
