using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Anaquel.Ai;
using Anaquel.Feeds;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    internal sealed partial class SettingsWindow
    {
        readonly SecretStore _secretStore = new SecretStore();
        readonly Dictionary<string, string> _newSecrets = new Dictionary<string, string>();
        readonly HashSet<string> _removedSecrets = new HashSet<string>();
        AiSettings _ai;
        string _aiProvider;
        string _summaryFolder = "";
        bool _loadingAi;

        void InitAiTab()
        {
            _ai = new AiSettings
            {
                Provider = _config.Ai.Provider, LmStudioUrl = _config.Ai.LmStudioUrl, LmStudioModel = _config.Ai.LmStudioModel,
                GeminiModel = _config.Ai.GeminiModel, ClaudeModel = _config.Ai.ClaudeModel, Temperature = _config.Ai.Temperature, Language = _config.Ai.Language,
            };
            _summaryFolder = _config.FeedSummaryFolder ?? "";

            _loadingAi = true;
            _aiProvider = _ai.Provider;
            ProviderBox.SelectedIndex = Math.Max(0, ProviderBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == _ai.Provider));
            LmUrlBox.Text = _ai.LmStudioUrl;
            TempBox.Text = _ai.Temperature.ToString("0.0#", CultureInfo.CurrentCulture);
            LangBox.Text = _ai.Language;
            SummaryPromptBox.Text = _config.SummaryPrompt ?? FeedSummaryPrompt.Default;
            TranslationPromptBox.Text = _config.TranslationPrompt ?? FeedTranslationPrompt.Default;
            _loadingAi = false;
            ShowProvider();

            ProviderBox.SelectionChanged += (_, __) => OnProviderChanged();
            ListModelsButton.Click += async (_, __) => await ListModelsAsync();
            RemoveKeyButton.Click += (_, __) =>
            {
                _removedSecrets.Add(AiSetup.SecretFor(_aiProvider));
                _newSecrets.Remove(AiSetup.SecretFor(_aiProvider));
                KeyBox.Password = "";
                ShowKeyHint();
            };
            SummaryInboxButton.Click += (_, __) => { _summaryFolder = ""; ShowSummaryFolder(); };
            SummaryChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta donde guardar los resúmenes", SelectedPath = _summaryFolder };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                _summaryFolder = dialog.SelectedPath.TrimEnd('\\', '/');
                ShowSummaryFolder();
            };
            RestoreSummaryPromptButton.Click += (_, __) => SummaryPromptBox.Text = FeedSummaryPrompt.Default;
            RestoreTranslationPromptButton.Click += (_, __) => TranslationPromptBox.Text = FeedTranslationPrompt.Default;
            ShowSummaryFolder();
            InitAiTasks();
        }

        void ShowSummaryFolder() =>
            SummaryFolderBox.Text = _summaryFolder.Length == 0 ? Config.InboxPath + "  (el Inbox)" : _summaryFolder;

        string SelectedProvider => (string)((ComboBoxItem)ProviderBox.SelectedItem)?.Tag ?? LlmClientFactory.LmStudio;

        string ModelOf(string provider) =>
            provider == LlmClientFactory.Gemini ? _ai.GeminiModel : provider == LlmClientFactory.Claude ? _ai.ClaudeModel : _ai.LmStudioModel;

        void SetModelOf(string provider, string model)
        {
            if (provider == LlmClientFactory.Gemini) _ai.GeminiModel = model;
            else if (provider == LlmClientFactory.Claude) _ai.ClaudeModel = model;
            else _ai.LmStudioModel = model;
        }

        void OnProviderChanged()
        {
            if (_loadingAi) return;
            // Keep what was typed for the provider being left, so switching back and forth loses nothing
            SetModelOf(_aiProvider, ModelBox.Text.Trim());
            if (KeyBox.Password.Length > 0) _newSecrets[AiSetup.SecretFor(_aiProvider)] = KeyBox.Password;
            _aiProvider = SelectedProvider;
            ShowProvider();
            RefreshTaskChoices(); // the default model of each provider is on the list
        }

        void ShowProvider()
        {
            var lm = _aiProvider == LlmClientFactory.LmStudio;
            LmUrlLabel.Visibility = LmUrlBox.Visibility = lm ? Visibility.Visible : Visibility.Collapsed;
            KeyLabel.Text = lm ? "Token (opcional)" : "Clave de API";

            _loadingAi = true;
            ModelBox.ItemsSource = null;
            ModelBox.Text = ModelOf(_aiProvider);
            KeyBox.Password = _newSecrets.TryGetValue(AiSetup.SecretFor(_aiProvider), out var typed) ? typed : "";
            _loadingAi = false;
            AiStatus.Text = "";
            ShowKeyHint();
        }

        void ShowKeyHint()
        {
            var secret = AiSetup.SecretFor(_aiProvider);
            var stored = _secretStore.Has(secret) && !_removedSecrets.Contains(secret);
            RemoveKeyButton.IsEnabled = stored;
            KeyHint.Text = stored
                ? "Hay una guardada (cifrada, solo para tu usuario en este equipo). Déjalo vacío para conservarla o escribe otra para sustituirla."
                : _aiProvider == LlmClientFactory.LmStudio
                    ? "LM Studio no suele pedir token. Se guarda cifrado si lo escribes."
                    : "Se guarda cifrada, solo para tu usuario en este equipo; nunca en el fichero de configuración.";
        }

        async System.Threading.Tasks.Task ListModelsAsync()
        {
            var provider = SelectedProvider;
            var secret = AiSetup.SecretFor(provider);
            var key = KeyBox.Password.Length > 0 ? KeyBox.Password : _removedSecrets.Contains(secret) ? null : _secretStore.Get(secret);

            ListModelsButton.IsEnabled = false;
            AiStatus.Text = "Consultando los modelos…";
            try
            {
                var client = LlmClientFactory.Create(provider, LmUrlBox.Text, key);
                var models = await client.ListModelsAsync(System.Threading.CancellationToken.None);
                var current = ModelBox.Text;
                ModelBox.ItemsSource = models;
                ModelBox.Text = !string.IsNullOrWhiteSpace(current) && models.Contains(current) ? current : models.FirstOrDefault() ?? current;
                AiStatus.Text = models.Count + " modelo(s) disponible(s) en " + client.DisplayName + ".";
                if (provider == LlmClientFactory.LmStudio) { _localModels = models.ToList(); RefreshTaskChoices(); }
            }
            catch (LlmException ex) { AiStatus.Text = ex.Message; }
            catch (Exception ex) { App.Log("ListModels", ex); AiStatus.Text = "No se pudieron listar los modelos: " + ex.Message; }
            finally { ListModelsButton.IsEnabled = true; }
        }

        /// <summary>Copies the IA tab into the configuration and writes the secrets. Called from Commit.</summary>
        void CommitAi()
        {
            SetModelOf(_aiProvider, ModelBox.Text.Trim());
            if (KeyBox.Password.Length > 0) _newSecrets[AiSetup.SecretFor(_aiProvider)] = KeyBox.Password;

            _config.Ai.Provider = SelectedProvider;
            _config.Ai.LmStudioUrl = LmUrlBox.Text.Trim();
            _config.Ai.LmStudioModel = _ai.LmStudioModel;
            _config.Ai.GeminiModel = _ai.GeminiModel;
            _config.Ai.ClaudeModel = _ai.ClaudeModel;
            _config.Ai.Language = string.IsNullOrWhiteSpace(LangBox.Text) ? "español" : LangBox.Text.Trim();
            if (double.TryParse(TempBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var temperature))
                _config.Ai.Temperature = Math.Max(0, Math.Min(2, temperature));

            CommitAiTasks();
            _config.FeedSummaryFolder = _summaryFolder;

            // A prompt equal to the built-in one is stored as null, so later improvements to the default still reach this user
            _config.SummaryPrompt = Same(SummaryPromptBox.Text, FeedSummaryPrompt.Default) ? null : SummaryPromptBox.Text;
            _config.TranslationPrompt = Same(TranslationPromptBox.Text, FeedTranslationPrompt.Default) ? null : TranslationPromptBox.Text;

            try
            {
                foreach (var name in _removedSecrets) _secretStore.Set(name, null);
                foreach (var pair in _newSecrets) _secretStore.Set(pair.Key, pair.Value);
            }
            catch (Exception ex)
            {
                App.Log("CommitAi.Secrets", ex);
                MessageBox.Show(this, "No se pudo guardar la clave: " + ex.Message, "IA");
            }
        }

        static bool Same(string a, string b) =>
            string.IsNullOrWhiteSpace(a) || a.Replace("\r\n", "\n").Trim() == b.Replace("\r\n", "\n").Trim();
    }
}
