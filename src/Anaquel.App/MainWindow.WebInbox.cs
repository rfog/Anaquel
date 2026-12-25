using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// The Inbox filed from the web (a phone or a tablet): the same operations as this window's buttons, on its thread, so a move goes on the undo list,
    /// every change is indexed and the relations and reading positions follow the file. Nothing here asks: the page asked before sending.
    /// </summary>
    public partial class MainWindow : IInboxFiling
    {
        Task<string> IInboxFiling.MoveAsync(string file, string folder) => Dispatcher.InvokeAsync(async () =>
        {
            RememberDestination(folder);
            var moved = await Transfer(new List<string> { file }, folder, false);
            if (moved == 0 || File.Exists(file)) throw new InvalidOperationException(Status.Text);
            var label = Path.GetFileName(folder.TrimEnd('\\', '/'));
            return "«" + Path.GetFileName(file) + "» movido a «" + (label.Length > 0 ? label : folder) + "»";
        }).Task.Unwrap();

        Task<string> IInboxFiling.RenameAsync(string file, string target) => Dispatcher.InvokeAsync(() =>
        {
            try { File.Move(file, target); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { throw new InvalidOperationException("No se pudo cambiar el nombre: " + ex.Message); }
            App.Info("Renombrar (web): " + file + " → " + target);
            Status.Text = "Desde la web: «" + Path.GetFileName(file) + "» ahora se llama «" + Path.GetFileName(target) + "».";
            RefreshTreeFolders(Path.GetDirectoryName(file));
            _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(file, target) }, true);
            return "Ahora se llama «" + Path.GetFileName(target) + "»";
        }).Task;

        Task<string> IInboxFiling.RecycleAsync(string file) => Dispatcher.InvokeAsync(async () =>
        {
            try { await Task.Run(() => RecycleBin.Send(file)); }
            catch (IOException ex) { throw new InvalidOperationException("No se pudo mandar a la Papelera: " + ex.Message); }
            App.Info("A la Papelera (web): " + file);
            Status.Text = "Desde la web: «" + Path.GetFileName(file) + "» enviado a la Papelera.";
            RefreshTreeFolders(Path.GetDirectoryName(file));
            _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(file, file) }, true);
            return "«" + Path.GetFileName(file) + "» enviado a la Papelera";
        }).Task.Unwrap();

        IReadOnlyList<FolderEntry> IInboxFiling.Folders()
        {
            // The same catalog and rescan rule as the move dialog; a web request does not wait for a rescan, it uses what is cached
            if (_catalog.Entries.Count == 0 || DateTime.UtcNow - _catalog.LastScanUtc > TimeSpan.FromSeconds(60))
                Dispatcher.BeginInvoke(new Action(() => _catalog.Refresh(Roots())));
            return _catalog.Entries;
        }
    }
}
