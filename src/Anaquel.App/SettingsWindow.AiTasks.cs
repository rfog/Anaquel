using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Anaquel.Ai;

namespace Anaquel
{
    /// <summary>Configuración › IA: the model of each task.</summary>
    internal sealed partial class SettingsWindow
    {
        sealed class ModelChoice
        {
            public string Spec { get; set; }
            public string Label { get; set; }
            public override string ToString() => Label;
        }

        Dictionary<string, string> _taskModels = new Dictionary<string, string>();
        List<string> _extraModels = new List<string>();
        List<string> _localModels = new List<string>();

        ComboBox TaskBox(string task) => task == AiTasks.Summary ? TaskSummaryBox : task == AiTasks.Translate ? TaskTranslateBox : TaskAskBox;

        void InitAiTasks()
        {
            _taskModels = new Dictionary<string, string>(_config.Ai.TaskModels ?? new Dictionary<string, string>());
            _extraModels = (_config.Ai.ExtraModels ?? new List<string>()).ToList();
            _localModels = (_config.Ai.LocalModels ?? new List<string>()).ToList();
            AskBeforeFallbackBox.IsChecked = _config.Ai.AskBeforeFallback;
            LmNativeApiBox.IsChecked = _config.Ai.LmStudioNativeApi;
            RefreshTaskChoices();

            RefreshLocalButton.Click += async (_, __) => await RefreshLocalModelsAsync();
            ModelBox.LostFocus += (_, __) => RefreshTaskChoices();
            AddModelButton.Click += (_, __) =>
            {
                var spec = AddModelWindow.Ask(this, SelectedProvider);
                if (spec == null) return;
                if (!_extraModels.Contains(spec)) _extraModels.Add(spec);
                RefreshTaskChoices();
                TaskStatus.Text = "Añadido: " + AiModels.Label(spec) + ". Ya puedes elegirlo en cada tarea.";
            };
        }

        /// <summary>Rebuilds the three lists from the default models typed above, the local list and the added ones, keeping what each task had chosen.</summary>
        void RefreshTaskChoices()
        {
            if (!_loadingAi) SetModelOf(_aiProvider, ModelBox.Text.Trim()); // the default model typed above is on the list too
            // What each task has chosen right now, so a refresh does not undo an unsaved choice
            foreach (var task in AiTasks.All)
            {
                var chosen = TaskBox(task).SelectedValue as string;
                if (TaskBox(task).ItemsSource != null) { if (string.IsNullOrEmpty(chosen)) _taskModels.Remove(task); else _taskModels[task] = chosen; }
            }

            var candidates = AiModels.Candidates(ModelOf(LlmClientFactory.LmStudio), ModelOf(LlmClientFactory.Gemini), ModelOf(LlmClientFactory.Claude), _localModels, _extraModels);
            foreach (var task in AiTasks.All)
            {
                var specs = candidates.ToList();
                if (_taskModels.TryGetValue(task, out var current) && !string.IsNullOrEmpty(current) && !specs.Contains(current)) specs.Add(current); // still shown if it was chosen earlier
                var choices = new List<ModelChoice> { new ModelChoice { Spec = "", Label = "(el modelo por defecto)" } };
                choices.AddRange(specs.Select(s => new ModelChoice { Spec = s, Label = AiModels.Label(s) }));
                var box = TaskBox(task);
                box.ItemsSource = choices;
                box.SelectedValue = _taskModels.TryGetValue(task, out var wanted) ? wanted : "";
                if (box.SelectedIndex < 0) box.SelectedIndex = 0;
            }
        }

        async System.Threading.Tasks.Task RefreshLocalModelsAsync()
        {
            var secret = AiSetup.SecretFor(LlmClientFactory.LmStudio);
            var token = _removedSecrets.Contains(secret) ? null : _secretStore.Get(secret);
            RefreshLocalButton.IsEnabled = false;
            TaskStatus.Text = "Consultando LM Studio…";
            try
            {
                var client = LlmClientFactory.Create(LlmClientFactory.LmStudio, LmUrlBox.Text, token);
                var models = await client.ListModelsAsync(System.Threading.CancellationToken.None);
                _localModels = models.ToList();
                RefreshTaskChoices();
                TaskStatus.Text = models.Count + " modelo(s) en LM Studio.";
            }
            catch (LlmException ex) { TaskStatus.Text = ex.Message; }
            catch (Exception ex) { App.Log("RefreshLocalModels", ex); TaskStatus.Text = "No se pudo consultar LM Studio: " + ex.Message; }
            finally { RefreshLocalButton.IsEnabled = true; }
        }

        void CommitAiTasks()
        {
            foreach (var task in AiTasks.All)
            {
                var chosen = TaskBox(task).SelectedValue as string;
                if (string.IsNullOrEmpty(chosen)) _taskModels.Remove(task); else _taskModels[task] = chosen;
            }
            _config.Ai.TaskModels = new Dictionary<string, string>(_taskModels);
            _config.Ai.ExtraModels = _extraModels.ToList();
            _config.Ai.LocalModels = _localModels.ToList();
            _config.Ai.AskBeforeFallback = AskBeforeFallbackBox.IsChecked == true;
            _config.Ai.LmStudioNativeApi = LmNativeApiBox.IsChecked == true;
        }
    }

    /// <summary>Small dialog: provider and model name of one model to add to the list.</summary>
    internal sealed class AddModelWindow : Window
    {
        readonly ComboBox _provider = new ComboBox { Margin = new Thickness(0, 4, 0, 10) };
        readonly TextBox _model = new TextBox { Margin = new Thickness(0, 4, 0, 14) };

        AddModelWindow(string provider)
        {
            Title = "Añadir un modelo";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            foreach (var p in new[] { LlmClientFactory.LmStudio, LlmClientFactory.Gemini, LlmClientFactory.Claude })
                _provider.Items.Add(new ComboBoxItem { Content = AiModels.ProviderName(p), Tag = p });
            _provider.SelectedIndex = Math.Max(0, new[] { LlmClientFactory.LmStudio, LlmClientFactory.Gemini, LlmClientFactory.Claude }.ToList().IndexOf(provider));

            var ok = new Button { Content = "Añadir", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 4, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
            ok.Click += (_, __) => { if (_model.Text.Trim().Length > 0) DialogResult = true; };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "Proveedor" });
            panel.Children.Add(_provider);
            panel.Children.Add(new TextBlock { Text = "Nombre del modelo (tal como lo da el proveedor, p. ej. gemini-2.5-flash)" });
            panel.Children.Add(_model);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (_, __) => _model.Focus();
        }

        /// <summary>The "Provider|model" added, or null.</summary>
        public static string Ask(Window owner, string provider)
        {
            var window = new AddModelWindow(provider) { Owner = owner };
            if (window.ShowDialog() != true) return null;
            return AiModels.Spec((string)((ComboBoxItem)window._provider.SelectedItem).Tag, window._model.Text.Trim());
        }
    }
}