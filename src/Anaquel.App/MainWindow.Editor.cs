using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Anaquel
{
    /// <summary>
    /// Reading and editing of the text (.txt, .md, .log) and RTF files of the Inbox, inside the preview pane. Reading is the usual preview;
    /// editing swaps it for a native editor with a bar (save, discard, and for RTF the formatting commands). Outside the Inbox nothing is
    /// editable. Saving keeps the file's encoding and line endings, checks that nobody else changed it, and replaces it in one step.
    /// </summary>
    public partial class MainWindow
    {
        static readonly string[] TextEditExtensions = { ".txt", ".md", ".log" };
        const string RtfExtension = ".rtf";
        const long MaxEditBytes = 5L * 1024 * 1024; // beyond this the editors get slow: read-only

        string _editPath;              // the file in the editor (null = not editing)
        bool _editRtf;
        bool _dirty;
        bool _loadingEditor;
        bool _rtfBackedUp;
        Encoding _editEncoding;
        bool _editBom;
        string _editEol = "\r\n";
        DateTime _editStamp;
        long _editLength;

        bool IsEditing => _editPath != null;

        /// <summary>
        /// The selection moved while a file is open in the editor. Browsing is free (the editor keeps its file, which saves to its own place wherever the
        /// list is), so only picking another single file to preview ends the editing, asking about unsaved changes. Nothing selected = keep editing.
        /// </summary>
        async void SelectionChangedWhileEditing()
        {
            string selected = null;
            try { var sel = _list.SelectedPaths; if (sel.Count == 1) selected = sel[0]; } catch (Exception) { }
            if (selected == null || string.Equals(selected, _editPath, StringComparison.OrdinalIgnoreCase)) return;
            if (!File.Exists(selected)) return;
            await LeaveEditingAsync(); // on Cancel the editor stays on its file
        }

        /// <summary>Runs <paramref name="proceed"/> once the edit is settled; on Cancel the editor stays and the tree goes back to the folder of its file.</summary>
        async void LeaveEditorThen(Action proceed)
        {
            var folder = _editPath == null ? null : Path.GetDirectoryName(_editPath);
            if (!await LeaveEditingAsync())
            {
                if (folder != null && Directory.Exists(folder)) GoTo(folder);
                return;
            }
            proceed();
        }

        void InitEditor()
        {
            ReadModeButton.Click += async (_, __) => await LeaveEditingAsync();
            EditModeButton.Click += (_, __) => BeginEditing();
            EditSaveButton.Click += (_, __) => SaveEditor();
            EditDiscardButton.Click += (_, __) => DiscardEdits();

            TextEditor.TextChanged += (_, __) => MarkDirty();
            RtfEditor.TextChanged += (_, __) => MarkDirty();
            // Ctrl+S saves the file being edited from anywhere in the window, also after browsing to another folder
            PreviewKeyDown += (s, e) => { if (IsEditing && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { SaveEditor(); e.Handled = true; } };

            // Formatting buttons act on the rich text box (the standard editing commands bring their own shortcuts and undo)
            void Command(Button button, RoutedCommand command) { button.Command = command; button.CommandTarget = RtfEditor; }
            Command(RtfBoldButton, EditingCommands.ToggleBold);
            Command(RtfItalicButton, EditingCommands.ToggleItalic);
            Command(RtfUnderlineButton, EditingCommands.ToggleUnderline);
            Command(RtfLeftButton, EditingCommands.AlignLeft);
            Command(RtfCenterButton, EditingCommands.AlignCenter);
            Command(RtfRightButton, EditingCommands.AlignRight);
            Command(RtfJustifyButton, EditingCommands.AlignJustify);
            Command(RtfBulletsButton, EditingCommands.ToggleBullets);
            Command(RtfNumbersButton, EditingCommands.ToggleNumbering);
            Command(RtfBiggerButton, EditingCommands.IncreaseFontSize);
            Command(RtfSmallerButton, EditingCommands.DecreaseFontSize);

            RtfFontBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            RtfFontBox.SelectionChanged += (_, __) =>
            {
                if (_loadingEditor || !(RtfFontBox.SelectedItem is string font) || !IsEditing || !_editRtf) return;
                RtfEditor.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily(font));
                RtfEditor.Focus();
            };
            RtfEditor.SelectionChanged += (_, __) =>
            {
                // The font box follows the caret (without applying anything)
                var current = RtfEditor.Selection.GetPropertyValue(TextElement.FontFamilyProperty) as FontFamily;
                if (current == null) return;
                _loadingEditor = true;
                RtfFontBox.SelectedItem = current.Source;
                _loadingEditor = false;
            };
        }

        /// <summary>True when the file can be edited here: a text or RTF file inside the Inbox, small enough.</summary>
        bool IsEditablePath(string path)
        {
            if (path == null || !FileOps.IsSameOrInside(path, Config.InboxPath)) return false;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (!(TextEditExtensions.Contains(ext) || ext == RtfExtension)) return false;
            try { return new FileInfo(path).Length <= MaxEditBytes; } catch (IOException) { return false; }
        }

        /// <summary>Shows the reading/editing bar for the file in view when it is editable (called whenever the selection changes).</summary>
        void UpdateEditBar(string file)
        {
            var editable = file != null && IsEditablePath(file);
            EditBar.Visibility = editable || IsEditing ? Visibility.Visible : Visibility.Collapsed;
            if (editable) EditFileLabel.Text = Path.GetFileName(file);
            ReadModeButton.IsEnabled = IsEditing;
            EditModeButton.IsEnabled = !IsEditing && editable;
            EditSaveButton.IsEnabled = EditDiscardButton.IsEnabled = IsEditing;
            EditDirtyText.Text = IsEditing && _dirty ? "● sin guardar" : "";
            RtfFormatBar.Visibility = IsEditing && _editRtf ? Visibility.Visible : Visibility.Collapsed;
            UpdateFindBar(file);
        }

        void MarkDirty()
        {
            if (_loadingEditor || !IsEditing) return;
            _dirty = true;
            EditDirtyText.Text = "● sin guardar";
        }

        void BeginEditing()
        {
            var file = _lastPreview;
            if (IsEditing || file == null || !IsEditablePath(file)) return;

            try
            {
                var bytes = File.ReadAllBytes(file);
                var info = new FileInfo(file);
                _editStamp = info.LastWriteTimeUtc;
                _editLength = info.Length;
                _editRtf = string.Equals(Path.GetExtension(file), RtfExtension, StringComparison.OrdinalIgnoreCase);
                _loadingEditor = true;
                try
                {
                    if (_editRtf)
                    {
                        RtfEditor.Document = new FlowDocument();
                        using (var stream = new MemoryStream(bytes))
                            new TextRange(RtfEditor.Document.ContentStart, RtfEditor.Document.ContentEnd).Load(stream, DataFormats.Rtf);
                        RtfEditor.Visibility = Visibility.Visible;
                        TextEditor.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        string text = DecodeText(bytes, out _editEncoding, out _editBom);
                        _editEol = DetectEol(text);
                        TextEditor.Text = text;
                        TextEditor.Visibility = Visibility.Visible;
                        RtfEditor.Visibility = Visibility.Collapsed;
                    }
                }
                finally { _loadingEditor = false; }

                _editPath = file;
                _dirty = false;
                _rtfBackedUp = false;
                Preview.Visibility = Visibility.Collapsed; // native window: hidden, not covered
                // The browser may still hold the file it was showing, which blocks swapping it on save
                try { Preview.CoreWebView2?.NavigateToString(""); } catch (Exception) { }
                UpdateEditBar(file);
                (_editRtf ? (Control)RtfEditor : TextEditor).Focus();
                // The caret goes to the end, where a note is usually continued
                if (_editRtf) { RtfEditor.CaretPosition = RtfEditor.Document.ContentEnd; RtfEditor.ScrollToEnd(); }
                else { TextEditor.CaretIndex = TextEditor.Text.Length; TextEditor.ScrollToEnd(); }
                AppLog.Info("Editor: abierto " + file + (_editRtf ? " (RTF)" : " (" + _editEncoding.EncodingName + ", saltos " + (_editEol == "\r\n" ? "CRLF" : "LF") + ")"));
            }
            catch (Exception ex)
            {
                App.Log("Editor.Begin " + file, ex);
                Status.Text = "No se pudo abrir el fichero para editarlo: " + ex.Message;
                _editPath = null;
                Preview.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Back to reading. Asks what to do with unsaved changes; false when the user chose to keep editing.</summary>
        async System.Threading.Tasks.Task<bool> LeaveEditingAsync()
        {
            if (!IsEditing) return true;
            if (!ResolveUnsavedEdits()) return false;

            var path = _editPath;
            _editPath = null;
            _dirty = false;
            TextEditor.Visibility = RtfEditor.Visibility = Visibility.Collapsed;
            TextEditor.Clear();
            RtfEditor.Document = new FlowDocument();
            Preview.Visibility = Visibility.Visible;
            _lastPreview = null; // the preview shows the file as it is now
            UpdateEditBar(path);
            UpdatePreview();
            await System.Threading.Tasks.Task.Yield();
            return true;
        }

        /// <summary>Save / discard / cancel when there are unsaved changes. False = stay in the editor.</summary>
        bool ResolveUnsavedEdits()
        {
            if (!IsEditing || !_dirty) return true;
            var answer = MessageBox.Show(this, "«" + Path.GetFileName(_editPath) + "» tiene cambios sin guardar.\n\nSí: guardarlos\nNo: descartarlos\nCancelar: seguir editando",
                "Anaquel", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.No) { _dirty = false; AppLog.Info("Editor: cambios descartados en " + _editPath); return true; }
            return SaveEditor();
        }

        void DiscardEdits()
        {
            if (!IsEditing) return;
            if (_dirty && MessageBox.Show(this, "¿Descartar los cambios y volver a leer el fichero?", "Anaquel", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var path = _editPath;
            _editPath = null;
            _dirty = false;
            _lastPreview = path;
            BeginEditing();
            AppLog.Info("Editor: cambios descartados en " + path);
        }

        bool SaveEditor()
        {
            if (!IsEditing) return true;
            var path = _editPath;
            try
            {
                // Somebody else (a sync client, another program) may have changed the file since it was opened
                var now = new FileInfo(path);
                if (now.Exists && (now.LastWriteTimeUtc != _editStamp || now.Length != _editLength) &&
                    MessageBox.Show(this, "«" + Path.GetFileName(path) + "» ha cambiado fuera de Anaquel desde que lo abriste.\n\n¿Sobrescribirlo con tu versión?",
                        "Anaquel", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;

                byte[] bytes;
                if (_editRtf)
                {
                    BackupOriginal(path);
                    using (var stream = new MemoryStream())
                    {
                        new TextRange(RtfEditor.Document.ContentStart, RtfEditor.Document.ContentEnd).Save(stream, DataFormats.Rtf);
                        bytes = stream.ToArray();
                    }
                }
                else
                {
                    var text = Regex.Replace(TextEditor.Text, "\r\n|\r|\n", _editEol);
                    var body = _editEncoding.GetBytes(text);
                    var preamble = _editBom ? _editEncoding.GetPreamble() : new byte[0];
                    bytes = preamble.Concat(body).ToArray();
                }

                // Written next to the file and swapped in one step: the original is never left half written
                var staging = Path.Combine(Path.GetDirectoryName(path), "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllBytes(staging, bytes);
                    ReplaceFile(staging, path, bytes);
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }

                var saved = new FileInfo(path);
                _editStamp = saved.LastWriteTimeUtc;
                _editLength = saved.Length;
                _dirty = false;
                EditDirtyText.Text = "";
                Status.Text = "Guardado «" + Path.GetFileName(path) + "».";
                AppLog.Info("Editor: guardado " + path + " (" + bytes.Length + " bytes)");
                _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(path, path) }, false);
                return true;
            }
            catch (Exception ex)
            {
                App.Log("Editor.Save " + path, ex);
                var holders = ex is IOException ? FileLocks.Holders(path) : new List<string>();
                if (holders.Count > 0) AppLog.Warn("Editor: el fichero lo tiene abierto: " + string.Join(", ", holders));
                MessageBox.Show(this, "No se pudo guardar:\n" + ex.Message +
                    (holders.Count > 0 ? "\n\nLo tiene abierto: " + string.Join(", ", holders) + ".\nTu texto sigue en el editor: inténtalo de nuevo en unos segundos." : ""),
                    "Anaquel", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        /// <summary>
        /// Swaps the written copy in. A program that has the file open without sharing deletion (a sync client scanning the Inbox, an antivirus) makes
        /// File.Replace fail for a while, so it is retried for a few seconds, then the content is written in place as a last resort.
        /// </summary>
        void ReplaceFile(string staging, string path, byte[] bytes)
        {
            const int attempts = 12;
            var previous = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                for (var i = 1; ; i++)
                {
                    try { File.Replace(staging, path, null); return; }
                    catch (IOException ex) when (i < attempts)
                    {
                        if (i == 1) AppLog.Warn("Editor: no se pudo reemplazar el fichero, se reintenta: " + ex.Message);
                        System.Threading.Thread.Sleep(500);
                    }
                    catch (IOException)
                    {
                        // Still locked: overwrite the content itself (readers that allow writing do not block this)
                        using (var stream = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.Read))
                            stream.Write(bytes, 0, bytes.Length);
                        AppLog.Warn("Editor: guardado escribiendo directamente sobre el fichero (no se pudo reemplazar)");
                        return;
                    }
                }
            }
            finally { Mouse.OverrideCursor = previous; }
        }

        /// <summary>The RTF editor may not keep every detail of a complex document: the first save of a session keeps the original in the profile.</summary>
        void BackupOriginal(string path)
        {
            if (_rtfBackedUp) return;
            var folder = Path.Combine(Config.Dir, "recovery");
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + "-" + DateTime.Now.ToString("yyyyMMddHHmmss") + Path.GetExtension(path));
            File.Copy(path, copy, true);
            _rtfBackedUp = true;
            AppLog.Info("Editor: copia del original RTF en " + copy);
        }

        /// <summary>Before the application exits: unsaved edits are saved, discarded or the exit is cancelled (not interactive: kept in the profile).</summary>
        bool ConfirmEditorOnExit(bool interactive)
        {
            if (!IsEditing || !_dirty) return true;
            if (interactive) return ResolveUnsavedEdits();

            // An exit asked for from outside (the installer's --quit): nobody to ask, so the text is kept aside rather than lost
            try
            {
                var folder = Path.Combine(Config.Dir, "recovery");
                Directory.CreateDirectory(folder);
                var name = Path.GetFileNameWithoutExtension(_editPath) + "-sin-guardar-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                if (_editRtf)
                    using (var stream = File.Create(Path.Combine(folder, name + ".rtf")))
                        new TextRange(RtfEditor.Document.ContentStart, RtfEditor.Document.ContentEnd).Save(stream, DataFormats.Rtf);
                else File.WriteAllText(Path.Combine(folder, name + ".txt"), TextEditor.Text, new UTF8Encoding(true));
                AppLog.Warn("Editor: salida con cambios sin guardar de " + _editPath + "; copia en " + folder);
            }
            catch (Exception ex) { App.Log("Editor.Recovery", ex); }
            return true;
        }

        static string DecodeText(byte[] bytes, out Encoding encoding, out bool bom)
        {
            bom = true;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) { encoding = new UTF8Encoding(true); return encoding.GetString(bytes, 3, bytes.Length - 3); }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) { encoding = new UnicodeEncoding(false, true); return encoding.GetString(bytes, 2, bytes.Length - 2); }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) { encoding = new UnicodeEncoding(true, true); return encoding.GetString(bytes, 2, bytes.Length - 2); }

            bom = false;
            try
            {
                encoding = new UTF8Encoding(false);
                return new UTF8Encoding(false, true).GetString(bytes); // strict: invalid bytes mean it is not UTF-8
            }
            catch (DecoderFallbackException)
            {
                // Older Spanish notes are often ANSI: saving them as UTF-8 would silently change them
                encoding = Encoding.GetEncoding(1252);
                return encoding.GetString(bytes);
            }
        }

        static string DetectEol(string text)
        {
            var crlf = Regex.Matches(text, "\r\n").Count;
            var lf = Regex.Matches(text, "(?<!\r)\n").Count;
            return crlf == 0 && lf > 0 ? "\n" : "\r\n";
        }
    }
}
