using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    /// <summary>Configuración › Sincronizar: the shared settings folder and this computer's folder aliases.</summary>
    internal sealed partial class SettingsWindow
    {
        MachineSettings _machine;

        void InitSyncTab()
        {
            _machine = MachineSettings.Load();
            SyncFolderBox.Text = _machine.SharedFolder ?? "";
            SyncRootsBox.Text = string.Join("\r\n", _machine.Roots.Select(r => r.Key + " = " + r.Value));
            SyncChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta sincronizada donde se guarda la configuración compartida", SelectedPath = SyncFolderBox.Text };
                if (dialog.ShowDialog() == Forms.DialogResult.OK) { SyncFolderBox.Text = dialog.SelectedPath.TrimEnd((char)92, '/'); ShowSyncStatus(); }
            };
            SyncFolderBox.TextChanged += (_, __) => ShowSyncStatus();
            SyncRootsBox.TextChanged += (_, __) => ShowSyncStatus();
            ShowSyncStatus();
            CleanOrphansButton.Click += async (_, __) => await CleanOrphansAsync();
        }

        /// <summary>Counts the reading positions and document relations that point to files that are gone, asks, and removes them.</summary>
        async System.Threading.Tasks.Task CleanOrphansAsync()
        {
            CleanOrphansButton.IsEnabled = false;
            try
            {
                CleanOrphansText.Text = "Revisando…";
                var found = await System.Threading.Tasks.Task.Run(() => new { Positions = PdfPositions.CleanOrphans(false), Relations = DocRelations.CleanOrphans(false) });
                if (found.Positions == 0 && found.Relations.Item1 == 0 && found.Relations.Item2 == 0) { CleanOrphansText.Text = "No hay nada que limpiar."; return; }

                var message = "Se quitarán:\n\n" +
                              "• " + found.Positions + " posición(es) de lectura de PDF (ficheros que ya no están, o más allá de las 100 últimas)\n" +
                              "• " + found.Relations.Item1 + " identificador(es) de documentos borrados\n" +
                              "• " + found.Relations.Item2 + " relación(es) de documentos derivados que ya no existen\n\n¿Limpiar?";
                if (MessageBox.Show(this, message, "Datos huérfanos", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { CleanOrphansText.Text = "No se ha cambiado nada."; return; }

                var done = await System.Threading.Tasks.Task.Run(() => new { Positions = PdfPositions.CleanOrphans(true), Relations = DocRelations.CleanOrphans(true) });
                CleanOrphansText.Text = "Hecho: " + done.Positions + " posiciones, " + done.Relations.Item1 + " identificadores y " + done.Relations.Item2 + " relaciones quitados.";
                AppLog.Info("Limpieza de datos huérfanos: " + CleanOrphansText.Text);
            }
            catch (Exception ex)
            {
                AppLog.Error("Limpieza de datos huérfanos", ex);
                CleanOrphansText.Text = "No se pudo limpiar: " + ex.Message;
            }
            finally { CleanOrphansButton.IsEnabled = true; }
        }

        void ShowSyncStatus()
        {
            var folder = SyncFolderBox.Text.Trim();
            if (folder.Length == 0) { SyncStatusText.Text = "La configuración no se comparte: cada equipo usa la suya."; return; }
            var file = Path.Combine(folder, SharedConfig.FileName);
            var info = File.Exists(file) ? "Ya hay un fichero compartido en esa carpeta." : "Todavía no hay fichero compartido: se creará al aceptar con la configuración de este equipo.";
            if (TryParseRoots(out var roots, out _) && File.Exists(file))
            {
                var missing = SharedConfig.MissingAliases(new MachineSettings { SharedFolder = folder, Roots = roots });
                if (missing.Count > 0) info += "\r\nFaltan alias en este equipo: " + string.Join(", ", missing.Select(m => "{" + m + "}")) + ". Sus carpetas no se encontrarán aquí.";
            }
            SyncStatusText.Text = info;
        }

        bool TryParseRoots(out Dictionary<string, string> roots, out string error)
        {
            roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            error = null;
            foreach (var raw in SyncRootsBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var eq = line.IndexOf('=');
                if (eq < 0) { error = "«" + line + "»: escribe Alias = carpeta."; return false; }
                var alias = line.Substring(0, eq).Trim().Trim('{', '}');
                var path = line.Substring(eq + 1).Trim().TrimEnd((char)92, '/');
                if (!Regex.IsMatch(alias, "^[A-Za-z0-9_]+$")) { error = "El alias «" + alias + "» solo puede tener letras, cifras y _."; return false; }
                if (!Path.IsPathRooted(path) || path.StartsWith("\\\\") && path.Length < 4) { error = "La carpeta del alias «" + alias + "» debe ser una ruta completa."; return false; }
                if (roots.ContainsKey(alias)) { error = "El alias «" + alias + "» está repetido."; return false; }
                roots[alias] = path;
            }
            return true;
        }

        bool ValidateSync()
        {
            if (!TryParseRoots(out var roots, out var error))
            {
                MessageBox.Show(this, error, "Sincronizar");
                Tabs.SelectedItem = SyncTab;
                return false;
            }

            var folder = SyncFolderBox.Text.Trim().TrimEnd((char)92, '/');
            if (folder.Length > 0 && !Path.IsPathRooted(folder))
            {
                MessageBox.Show(this, "La carpeta compartida debe ser una ruta completa.", "Sincronizar");
                Tabs.SelectedItem = SyncTab;
                return false;
            }

            var changed = !string.Equals(folder, (_machine.SharedFolder ?? "").TrimEnd((char)92, '/'), StringComparison.OrdinalIgnoreCase);
            if (changed && folder.Length > 0 && File.Exists(Path.Combine(folder, SharedConfig.FileName)))
            {
                var answer = MessageBox.Show(this,
                    "En esa carpeta ya hay una configuración compartida.\n\nSí = usarla (la de este equipo se descarta para lo compartido; Anaquel la cargará al reiniciar).\nNo = sobrescribirla con la configuración de este equipo.",
                    "Sincronizar", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) { Tabs.SelectedItem = SyncTab; return false; }
                if (answer == MessageBoxResult.Yes)
                {
                    _machine.SharedFolder = folder;
                    _machine.Roots = roots;
                    _machine.Save();
                    SharedConfig.WriteSuspended = true; // the running app still has the old settings: they must not overwrite the shared file
                    AppLog.Info("Sincronizar: se usará la configuración compartida de " + folder + " (pendiente de reiniciar)");
                    MessageBox.Show(this, "Cierra Anaquel del todo (botón de apagado) y ábrelo otra vez para cargar la configuración compartida.", "Sincronizar");
                    DialogResult = false;
                    return false;
                }
            }
            return true;
        }

        void CommitSync()
        {
            if (!TryParseRoots(out var roots, out _)) return;
            _machine.SharedFolder = SyncFolderBox.Text.Trim().TrimEnd((char)92, '/');
            _machine.Roots = roots;
            try { _machine.Save(); AppLog.Info("Sincronizar: carpeta «" + _machine.SharedFolder + "», " + roots.Count + " alias"); }
            catch (Exception ex) { App.Log("CommitSync", ex); }
        }
    }
}
