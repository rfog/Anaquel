using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>"Traducir al mismo formato": the selected documents are translated to Spanish (text only, like feed articles) and saved to the Inbox in their own format.</summary>
    public partial class MainWindow
    {
        CancellationTokenSource _docTranslateCts;

        /// <summary>
        /// One document translated to Spanish in its own format (html → html, text → text, Markdown → Markdown: «Nombre_ES.ext» in <paramref name="folder"/>, also
        /// copied to the cache). Formats that cannot be rewritten in place (PDF, Word, ePub…) are laid out again from their text and printed as «Nombre_ES.pdf».
        /// Path is null when there is nothing to translate or the model gave nothing usable, with the reason in Problem. Used by the button and by the rule action.
        /// </summary>
        async Task<(string Path, string Problem)> TranslateFileAsync(string file, Anaquel.Ai.ILlmClient client, string model, string css, PdfProfile profile,
            string folder, CancellationToken ct, Action<string> progress)
        {
            var name = System.IO.Path.GetFileName(file);
            var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
            if (ImageExtensions.Contains(ext)) return (null, "una imagen no tiene texto que traducir (usa antes OCR)");

            var kind = DocumentTranslator.KindOf(ext);
            if (kind != DocumentKind.None) return await TranslateSameFormatAsync(file, kind, client, model, folder, ct, progress);

            var text = await Task.Run(() => ReadDocumentText(file));
            if (string.IsNullOrWhiteSpace(text)) return (null, "no tiene texto (¿escaneado? usa antes OCR)");
            var body = TextToHtml(text);

            AppLog.Info("Traducir documento «" + name + "» con " + client.DisplayName + " (" + model + ")");
            var started = System.Diagnostics.Stopwatch.StartNew();
            var entry = new FeedEntry(file, System.IO.Path.GetFileNameWithoutExtension(file), "", File.GetLastWriteTime(file), null, body, "Documento");
            var outcome = await FeedTranslator.TranslateAsync(client, model, _config.TranslationPrompt, _config.Ai.Temperature, entry, ct,
                message => Dispatcher.BeginInvoke(new Action(() => progress("«" + name + "»: " + message))), AppLog.Info);
            if (outcome.Result == null) return (null, outcome.Status);

            progress("Generando el PDF de «" + name + "»…");
            var html = ArticleHtmlBuilder.Build(outcome.Result.Entry, css);
            Directory.CreateDirectory(folder);
            var target = FileOps.UniquePath(System.IO.Path.Combine(folder, Anaquel.Search.FileNames.Sanitize(System.IO.Path.GetFileNameWithoutExtension(file)) + "_ES.pdf"), false);
            await _feeds.Renderer.RenderAsync(html, target, profile, outcome.Result.Entry.Title);
            CacheMirror.Copy(_config.CacheFolder, target, false);
            AppLog.Info("Traducir documento «" + name + "»: " + outcome.Status + " → " + target + " (" + started.Elapsed.TotalSeconds.ToString("0") + " s)");
            return (target, null);
        }

        async Task<(string Path, string Problem)> TranslateSameFormatAsync(string file, DocumentKind kind, Anaquel.Ai.ILlmClient client, string model, string folder,
            CancellationToken ct, Action<string> progress)
        {
            var name = System.IO.Path.GetFileName(file);
            AppLog.Info("Traducir documento «" + name + "» (mismo formato) con " + client.DisplayName + " (" + model + ")");
            var started = System.Diagnostics.Stopwatch.StartNew();
            var content = await Task.Run(() => TextFileIo.Read(file));
            var outcome = await DocumentTranslator.TranslateAsync(client, model, _config.TranslationPrompt, _config.Ai.Temperature, kind, content.Text, ct,
                message => Dispatcher.BeginInvoke(new Action(() => progress("«" + name + "»: " + message))), AppLog.Info);
            if (outcome.Text == null) return (null, outcome.Status);

            Directory.CreateDirectory(folder);
            var target = FileOps.UniquePath(System.IO.Path.Combine(folder, Anaquel.Search.FileNames.Sanitize(System.IO.Path.GetFileNameWithoutExtension(file)) + "_ES" + System.IO.Path.GetExtension(file)), false);
            await Task.Run(() => TextFileIo.Write(target, outcome.Text, content.Bom, content.NewLine));
            CacheMirror.Copy(_config.CacheFolder, target, false);
            AppLog.Info("Traducir documento «" + name + "»: " + outcome.Status + " → " + target + " (" + started.Elapsed.TotalSeconds.ToString("0") + " s)");
            return (target, null);
        }

        async Task TranslateDocumentsAsync()
        {
            // While it runs, the same button cancels
            if (_docTranslateCts != null) { _docTranslateCts.Cancel(); return; }

            var files = SelectedFiles();
            if (files.Count == 0) return;

            var problems = new List<string>();
            var (client, model) = AiSetup.Create(_config, _secrets, problems, AiTasks.Translate);
            if (client == null || problems.Count > 0) { Status.Text = string.Join(" ", problems); return; }

            _docTranslateCts = new CancellationTokenSource();
            var ct = _docTranslateCts.Token;
            TranslateDocButton.ToolTip = "Cancelar la traducción en curso";
            var created = new List<string>();
            try
            {
                var profile = _feeds.CurrentProfile;
                var css = await _feeds.LoadCssAsync(profile, _cssOverride);
                Directory.CreateDirectory(Config.InboxPath);

                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(file);

                    try
                    {
                        Status.Text = "Leyendo «" + name + "» (" + (created.Count + problems.Count + 1) + "/" + files.Count + ")…";
                        var translation = await TranslateFileAsync(file, client, model, css, profile, Config.InboxPath, ct, message => Status.Text = message);
                        if (translation.Path == null) { problems.Add(name + ": " + translation.Problem); continue; }
                        created.Add(translation.Path);
                        DocRelations.Add(translation.Path, file, "traducción");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        App.Log("TranslateDocument " + file, ex);
                        problems.Add(name + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { problems.Add("cancelado"); AppLog.Warn("Traducir documentos: cancelado"); }
            catch (Exception ex) { App.Log("TranslateDocuments", ex); problems.Add(ex.Message); }
            finally
            {
                _docTranslateCts.Dispose();
                _docTranslateCts = null;
                TranslateDocButton.ToolTip = "Traducir al español los documentos seleccionados y guardar el resultado en el Inbox con el mismo formato (con la IA de Configuración › IA)";
            }

            if (created.Count > 0) _ = IndexAfterTransferAsync(created.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
            Status.Text = (created.Count > 0 ? created.Count + " documento(s) traducido(s) en el Inbox" : "No se creó ningún documento") + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }
    }
}