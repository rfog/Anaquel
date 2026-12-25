using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    internal sealed partial class SettingsWindow
    {
        string _inboxFolder = "";

        void InitInboxControls()
        {
            _inboxFolder = _config.InboxFolder ?? "";
            InboxChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta del Inbox", SelectedPath = ShownInbox() };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                _inboxFolder = dialog.SelectedPath.TrimEnd((char)92, (char)47);
                ShowInbox();
            };
            InboxDefaultButton.Click += (_, __) => { _inboxFolder = ""; ShowInbox(); };
            ShowInbox();
        }

        static string DefaultInbox => Config.DefaultInboxPath;

        string ShownInbox() => _inboxFolder.Length == 0 ? DefaultInbox : _inboxFolder;

        void ShowInbox() => InboxBox.Text = _inboxFolder.Length == 0 ? DefaultInbox + "  (por defecto)" : _inboxFolder;

        /// <summary>
        /// Applies a changed Inbox folder: validates it, offers to move what is inside the old one, and switches the app to the new one.
        /// Returns false to stay in the dialog.
        /// </summary>
        bool ApplyInboxChange()
        {
            var oldPath = Config.InboxPath;
            var newPath = ShownInbox();
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANAQUEL_INBOX"))) return true; // test override: never changed from here
            if (FileOps.SamePath(oldPath, newPath)) { _config.InboxFolder = _inboxFolder; Config.InboxOverride = _inboxFolder; return true; }

            string problem = null;
            if (FileOps.IsSameOrInside(newPath, oldPath)) problem = "El nuevo Inbox no puede estar dentro del actual.";
            else if (FileOps.IsSameOrInside(oldPath, newPath)) problem = "El nuevo Inbox no puede contener al actual.";
            else if (!string.IsNullOrEmpty(_watch) && InboxWatcher.Validate(_watch, newPath) != null) problem = "Conflicto con la carpeta monitorizada: " + InboxWatcher.Validate(_watch, newPath);
            else if (_config.Bases.Any(b => FileOps.IsSameOrInside(newPath, b) || FileOps.IsSameOrInside(b, newPath))) problem = "El Inbox no puede estar dentro de una base ni contener a una.";
            if (problem != null) { MessageBox.Show(this, problem, "Inbox"); Tabs.SelectedItem = GeneralTab; return false; }

            try { Directory.CreateDirectory(newPath); }
            catch (Exception ex) { MessageBox.Show(this, "No se pudo crear la carpeta: " + ex.Message, "Inbox"); Tabs.SelectedItem = GeneralTab; return false; }

            var items = Directory.Exists(oldPath) ? Directory.GetFileSystemEntries(oldPath).ToList() : new List<string>();
            if (items.Count > 0)
            {
                var answer = MessageBox.Show(this,
                    "El Inbox actual tiene " + items.Count + " elemento(s).\n\n¿Mover su contenido a la carpeta nueva?\n\n«Sí» los mueve; «No» los deja donde están (dejarán de verse en el Inbox).",
                    "Cambiar el Inbox", MessageBoxButton.YesNoCancel);
                if (answer == MessageBoxResult.Cancel) return false;
                if (answer == MessageBoxResult.Yes)
                {
                    var failed = new List<string>();
                    System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                    try
                    {
                        foreach (var item in items)
                        {
                            try { FileOps.Move(item, newPath); }
                            catch (Exception ex) { failed.Add(Path.GetFileName(item) + ": " + ex.Message); App.Log("MoveInbox " + item, ex); }
                        }
                    }
                    finally { System.Windows.Input.Mouse.OverrideCursor = null; }
                    if (failed.Count > 0)
                        MessageBox.Show(this, failed.Count + " elemento(s) no se pudieron mover y siguen en el Inbox anterior:\n" + string.Join("\n", failed.Take(8)), "Inbox");
                    AppLog.Info("Inbox cambiado de " + oldPath + " a " + newPath + " (" + (items.Count - failed.Count) + " movidos)");
                }
            }

            _config.InboxFolder = _inboxFolder;
            Config.InboxOverride = _inboxFolder;
            return true;
        }
    }
}
