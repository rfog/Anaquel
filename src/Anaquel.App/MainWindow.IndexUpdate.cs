using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Anaquel
{
    /// <summary>The toolbar button that updates every index in the background, one after another, reporting in the status bar. A second click cancels.</summary>
    public partial class MainWindow
    {
        CancellationTokenSource _updateAllCts;

        async Task UpdateAllIndexesAsync()
        {
            if (_updateAllCts != null) { _updateAllCts.Cancel(); return; }
            if (!_index.TryBeginUpdate()) { Status.Text = "Ya hay una actualización de índices en curso (¿la ventana de índices?)."; return; }

            // Only indexes that exist: creating the first index of a base can take hours and is done on purpose from «Índices…»
            var definitions = _index.Definitions(_config).Where(d => Directory.Exists(d.BaseRoot) && _index.MetadataFor(d) != null).ToList();
            if (definitions.Count == 0) { _index.EndUpdate(); Status.Text = "No hay índices que actualizar: créalos desde «Índices…»."; return; }

            _updateAllCts = new CancellationTokenSource();
            var ct = _updateAllCts.Token;
            UpdateIndexesButton.ToolTip = "Pausar la actualización de los índices (lo hecho se guarda)";
            AppLog.Info("Actualizar todos los índices en segundo plano: " + string.Join(", ", definitions.Select(d => d.Name)));
            var done = 0;
            var failed = 0;
            var changed = 0;
            try
            {
                foreach (var definition in definitions)
                {
                    ct.ThrowIfCancellationRequested();
                    var label = "Índice «" + definition.Name + "» (" + (done + 1) + "/" + definitions.Count + ")";
                    Status.Text = label + "…";
                    var progress = new Progress<Anaquel.Search.Indexing.IndexProgress>(p =>
                        Status.Text = label + ": " + p.Phase + (p.Total > 0 ? " " + p.Processed + "/" + p.Total : ""));
                    try
                    {
                        var result = await _index.UpdateAsync(definition, false, progress, ct);
                        changed += result.Added + result.Updated + result.Removed;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { failed++; App.Log("UpdateAllIndexes " + definition.Name, ex); }
                    done++;
                }
                var message = definitions.Count + " índice(s) actualizados" + (changed > 0 ? ": " + changed + " cambio(s)" : ", sin cambios") + (failed > 0 ? " — " + failed + " con error (mira el registro)" : "");
                Status.Text = message;
                _tray?.ShowBalloonTip(3000, "Índices", message, failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            catch (OperationCanceledException) { Status.Text = "Actualización de índices en pausa (" + done + " de " + definitions.Count + " hechos); lo procesado está guardado y continuará la próxima vez."; }
            finally
            {
                _updateAllCts.Dispose();
                _updateAllCts = null;
                _index.EndUpdate();
                UpdateIndexesButton.ToolTip = "Actualizar todos los índices en segundo plano (otro clic la pausa)";
            }
        }
    }
}