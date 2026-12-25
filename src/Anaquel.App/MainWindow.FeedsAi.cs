using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>Summarise and translate the selected feed entry with the model chosen in Configuración › IA.</summary>
    public partial class MainWindow
    {
        void OpenSummary()
        {
            var item = SelectedFeedItem;
            if (item == null) return;

            // The summary is made from the original text (the article's own words), not from a translation of it
            var window = new FeedSummaryWindow(_config, _secrets, item.Effective) { Owner = this };
            window.Show();
        }

        async Task ToggleTranslationAsync()
        {
            // While a translation runs, the same button cancels it
            if (_translateCts != null) { _translateCts.Cancel(); return; }

            var item = SelectedFeedItem;
            if (item == null) return;
            if (item.Translation != null)
            {
                item.Translation = null;
                FeedStatus.Text = "Mostrando el original.";
                UpdateFeedButtons();
                PreviewFeedItem();
                return;
            }

            var problems = new List<string>();
            var (client, model) = AiSetup.Create(_config, _secrets, problems, AiTasks.Translate);
            if (client == null || problems.Count > 0) { FeedStatus.Text = string.Join(" ", problems); return; }

            _translateCts = new CancellationTokenSource();
            var ct = _translateCts.Token;
            UpdateFeedButtons();
            var started = System.Diagnostics.Stopwatch.StartNew();
            AppLog.Info("Traducir «" + item.Effective.Title + "» con " + client.DisplayName + " (" + model + ")");
            try
            {
                var outcome = await FeedTranslator.TranslateAsync(client, model, _config.TranslationPrompt, _config.Ai.Temperature, item.Effective, ct,
                    message => Dispatcher.BeginInvoke(new Action(() => FeedStatus.Text = message)), AppLog.Info);

                if (outcome.Result != null)
                {
                    item.Translation = outcome.Result.Entry;
                    item.TranslationInfo = outcome.Result.Language;
                    if (ReferenceEquals(SelectedFeedItem, item)) PreviewFeedItem(); // the user may have moved to another entry meanwhile
                }
                AppLog.Info("Traducir «" + item.Effective.Title + "»: " + outcome.Status + " (" + started.Elapsed.TotalSeconds.ToString("0") + " s)");
                FeedStatus.Text = outcome.Status;
            }
            catch (OperationCanceledException) { AppLog.Warn("Traducir «" + item.Effective.Title + "»: cancelada"); FeedStatus.Text = "Traducción cancelada."; }
            catch (Exception ex)
            {
                App.Log("Translate", ex);
                FeedStatus.Text = "No se pudo traducir: " + ex.Message;
            }
            finally
            {
                _translateCts.Dispose();
                _translateCts = null;
                UpdateFeedButtons();
            }
        }
    }
}
