using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>Where a summary is saved and under what name.</summary>
    internal static class FeedSummaryStore
    {
        /// <summary>Writes the Markdown next to the other documents (the Inbox unless another folder is configured); returns the path.</summary>
        public static string Save(Config config, FeedEntry entry, string markdown, string fileBase = null, string overwrite = null, string folderOverride = null)
        {
            var folder = folderOverride ?? (string.IsNullOrWhiteSpace(config.FeedSummaryFolder) ? Config.InboxPath : config.FeedSummaryFolder);
            Directory.CreateDirectory(folder);
            var name = Anaquel.Search.FileNames.Sanitize(fileBase ?? ArticleHtmlBuilder.SuggestFileName(entry)) + ".md";
            var target = overwrite ?? FileOps.UniquePath(Path.Combine(folder, name), false);

            // Written to a temp file and moved in one step: the destination never shows a half-written note
            var temp = Path.Combine(Config.Dir, "temp");
            Directory.CreateDirectory(temp);
            var staging = Path.Combine(temp, "~" + Guid.NewGuid().ToString("N") + ".md");
            File.WriteAllText(staging, markdown, new UTF8Encoding(false));
            if (overwrite != null && File.Exists(target)) File.Delete(target);
            File.Move(staging, target);
            CacheMirror.Copy(config.CacheFolder, target, false);
            return target;
        }
    }

    /// <summary>The summary of one entry, editable before it is copied or saved as a Markdown note.</summary>
    internal sealed partial class FeedSummaryWindow : Window
    {
        readonly Config _config;
        readonly SecretStore _secrets;
        readonly FeedEntry _entry;
        readonly string _fileBase;
        /// <summary>The document being summarised (null for a feed entry): the saved note is registered as made from it.</summary>
        readonly string _originPath;
        CancellationTokenSource _cts;
        /// <summary>The note written automatically after generating; «Guardar» and «Regenerar» update this file instead of making copies.</summary>
        string _savedPath;

        public FeedSummaryWindow(Config config, SecretStore secrets, FeedEntry entry, string fileBase = null, string originPath = null)
        {
            InitializeComponent();
            _config = config;
            _secrets = secrets;
            _entry = entry;
            _fileBase = fileBase;
            _originPath = originPath;
            Title = "Resumen — " + entry.Title;
            EntryTitle.Text = entry.Title;
            TextInset.KeepOffScrollBar(SummaryBox, 16);

            RegenerateButton.Click += async (_, __) => await GenerateAsync();
            CopyButton.Click += (_, __) =>
            {
                if (SummaryBox.Text.Length == 0) return;
                try { Clipboard.SetText(SummaryBox.Text); StatusText.Text = "Copiado al portapapeles."; }
                catch (Exception ex) { StatusText.Text = "No se pudo copiar: " + ex.Message; }
            };
            SaveButton.Click += (_, __) => Save();
            CloseButton.Click += (_, __) => Close();
            Closed += (_, __) => _cts?.Cancel();
            Loaded += async (_, __) => await GenerateAsync();
        }

        async System.Threading.Tasks.Task GenerateAsync()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            var problems = new List<string>();
            var (client, model) = AiSetup.Create(_config, _secrets, problems, AiTasks.Summary);
            if (client == null || problems.Count > 0)
            {
                StatusText.Text = string.Join(" ", problems);
                return;
            }

            RegenerateButton.IsEnabled = SaveButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            StatusText.Text = "Generando el resumen con " + client.DisplayName + " (" + model + ")…";
            var started = System.Diagnostics.Stopwatch.StartNew();
            AppLog.Info("Resumir «" + _entry.Title + "» con " + client.DisplayName + " (" + model + ")");
            try
            {
                var outcome = await FeedSummarizer.GenerateAsync(client, model, _config.SummaryPrompt, _config.Ai.Temperature, _config.Ai.Language,
                    _entry, ct, message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message)));
                if (ct.IsCancellationRequested) return;
                if (outcome.Markdown != null) SummaryBox.Text = outcome.Markdown;
                AppLog.Info("Resumir «" + _entry.Title + "»: " + outcome.Status + " (" + started.Elapsed.TotalSeconds.ToString("0") + " s)");
                StatusText.Text = outcome.Status;
                if (outcome.Markdown != null) Save(automatic: true);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Log("FeedSummary", ex);
                StatusText.Text = "No se pudo generar el resumen: " + ex.Message;
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    Busy.Visibility = Visibility.Collapsed;
                    RegenerateButton.IsEnabled = SaveButton.IsEnabled = true;
                }
            }
        }

        void Save(bool automatic = false)
        {
            if (SummaryBox.Text.Trim().Length == 0) { if (!automatic) StatusText.Text = "No hay nada que guardar."; return; }
            try
            {
                var path = _savedPath = FeedSummaryStore.Save(_config, _entry, SummaryBox.Text, _fileBase, _savedPath);
                var where = FileOps.SamePath(Path.GetDirectoryName(path), Config.InboxPath) ? "el Inbox" : Path.GetDirectoryName(path);
                StatusText.Text = "Guardado en " + where + ": " + Path.GetFileName(path) + (automatic ? " (puedes editarlo y pulsar «Guardar»)" : "");
                App.Info("Resumen de feed: " + path);
                if (_originPath != null) DocRelations.Add(path, _originPath, "resumen");
            }
            catch (Exception ex)
            {
                App.Log("FeedSummary.Save", ex);
                StatusText.Text = "No se pudo guardar: " + ex.Message;
            }
        }
    }
}
