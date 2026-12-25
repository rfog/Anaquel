using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.VisualBasic.FileIO;

namespace Anaquel
{
    /// <summary>What one move or copy did, so it can be taken back.</summary>
    internal sealed class UndoEntry
    {
        public bool Copy;
        public string DestinationLabel;
        /// <summary>Original path and where the item ended up (the name can differ: "(2)" when it already existed).</summary>
        public List<KeyValuePair<string, string>> Items = new List<KeyValuePair<string, string>>();

        public string Describe()
        {
            var what = Items.Count == 1 ? "«" + Path.GetFileName(Items[0].Value) + "»" : Items.Count + " elementos";
            return (Copy ? "copiar " : "mover ") + what + " a «" + DestinationLabel + "»";
        }
    }

    public partial class MainWindow
    {
        const int MaxUndo = 30;
        readonly List<UndoEntry> _undo = new List<UndoEntry>();

        void InitUndo()
        {
            UndoButton.Click += async (_, __) => await UndoLastAsync();
            UpdateUndoButton();
        }

        void PushUndo(UndoEntry entry)
        {
            _undo.Add(entry);
            if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
            UpdateUndoButton();
        }

        void UpdateUndoButton()
        {
            var last = _undo.LastOrDefault();
            UndoButton.IsEnabled = last != null;
            UndoButton.ToolTip = last == null
                ? "No hay nada que deshacer (" + _config.ShortcutKeys.Undo + ")"
                : "Deshacer: " + last.Describe() + " (" + _config.ShortcutKeys.Undo + ")";
        }

        /// <summary>
        /// Reverts the most recent move or copy. A move goes back to where it came from (a numbered name if that name is taken now);
        /// the copies of a copy go to the Recycle Bin rather than being deleted for good.
        /// </summary>
        async Task UndoLastAsync()
        {
            if (_undo.Count == 0) { Status.Text = "No hay nada que deshacer."; return; }
            var entry = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            UpdateUndoButton();
            Status.Text = "Deshaciendo…";

            var restored = 0;
            var problems = new List<string>();
            var touched = new List<string>();
            await Task.Run(() =>
            {
                // Reverse order, in case one item sits inside another
                foreach (var item in Enumerable.Reverse(entry.Items))
                {
                    var original = item.Key;
                    var now = item.Value;
                    try
                    {
                        if (!File.Exists(now) && !Directory.Exists(now)) { problems.Add(Path.GetFileName(now) + ": ya no está donde se dejó"); continue; }
                        touched.Add(Path.GetDirectoryName(now.TrimEnd('\\', '/')));

                        if (entry.Copy)
                        {
                            if (Directory.Exists(now)) FileSystem.DeleteDirectory(now, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                            else FileSystem.DeleteFile(now, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        }
                        else
                        {
                            var home = Path.GetDirectoryName(original.TrimEnd('\\', '/'));
                            Directory.CreateDirectory(home);
                            FileOps.Move(now, home);
                            touched.Add(home);
                        }
                        App.Info(entry.Copy ? "Deshacer copia (a la Papelera): " + now : "Deshacer movimiento: " + now + " → " + original);
                        restored++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(Path.GetFileName(now) + ": " + ex.Message);
                        App.Log("Undo " + now, ex);
                    }
                }
            });

            var message = "Deshecho: " + entry.Describe() + " (" + restored + " elemento(s))";
            if (problems.Count > 0) message += " — " + problems.Count + " con problemas: " + problems[0];
            Status.Text = message;
            App.Info(message);
            RefreshTreeFolders(touched.ToArray());
            RefreshResultsAvailability();
        }
    }
}
