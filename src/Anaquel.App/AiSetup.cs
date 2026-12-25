using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Anaquel.Ai;

namespace Anaquel
{
    /// <summary>Builds the language-model client chosen in Configuración › IA, with its key from the secret store.</summary>
    internal static class AiSetup
    {
        public static string SecretFor(string provider)
        {
            switch (provider)
            {
                case LlmClientFactory.Gemini: return SecretNames.GeminiKey;
                case LlmClientFactory.Claude: return SecretNames.ClaudeKey;
                default: return SecretNames.LmStudioToken;
            }
        }

        public static string ModelFor(AiSettings ai)
        {
            switch (ai.Provider)
            {
                case LlmClientFactory.Gemini: return ai.GeminiModel;
                case LlmClientFactory.Claude: return ai.ClaudeModel;
                default: return ai.LmStudioModel;
            }
        }

        /// <summary>
        /// The client and model for a task: the one chosen for it in Configuración › IA, or the default one. A task model that cannot be set up
        /// (missing key) falls back to the default right here; one that fails when asked falls back inside <see cref="FallbackLlmClient"/>.
        /// </summary>
        public static (ILlmClient Client, string Model) Create(Config config, SecretStore secrets, List<string> problems, string task)
        {
            var main = CreateDefault(config, secrets, problems, task);
            if (task == null || main.Client == null) return main;

            var ai = config.Ai;
            if (ai.TaskModels == null || !ai.TaskModels.TryGetValue(task, out var spec) || string.IsNullOrWhiteSpace(spec)) return main;
            string provider, model;
            if (!AiModels.TryParse(spec, out provider, out model)) return main;
            if (provider == ai.Provider && string.Equals(model, main.Model, StringComparison.Ordinal)) return main; // the same as the default

            try
            {
                var client = LlmClientFactory.Create(provider, ai.LmStudioUrl, secrets.Get(SecretFor(provider)), ai.LmStudioOptions(task));
                AppLog.Info("IA: la tarea «" + task + "» usa " + AiModels.Label(spec) + " (por defecto: " + AiModels.Label(AiModels.Spec(ai.Provider, main.Model)) + ")");
                return (new FallbackLlmClient(client, main.Client, main.Model, ai.AskBeforeFallback ? AskFallback : (Func<string, Task<bool>>)null), model);
            }
            catch (LlmException ex)
            {
                AppLog.Warn("IA: no se pudo preparar " + AiModels.Label(spec) + " para «" + task + "» (" + ex.Message + "); se usa el modelo por defecto");
                return main;
            }
        }

        /// <summary>Asks in the window in front (or the main one) whether to go on with the default model; called from any thread.</summary>
        static Task<bool> AskFallback(string message)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return Task.FromResult(false);
            return app.Dispatcher.InvokeAsync(() =>
            {
                var owner = app.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
                var answer = owner != null && owner.IsVisible
                    ? System.Windows.MessageBox.Show(owner, message, "IA", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No)
                    : System.Windows.MessageBox.Show(message, "IA", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No);
                AppLog.Info("IA: " + (answer == System.Windows.MessageBoxResult.Yes ? "se sigue con el modelo por defecto" : "no se usa el modelo por defecto"));
                return answer == System.Windows.MessageBoxResult.Yes;
            }).Task;
        }

        /// <summary>The default client and model, or (null, null) after adding what is missing to <paramref name="problems"/>.</summary>
        public static (ILlmClient Client, string Model) Create(Config config, SecretStore secrets, List<string> problems) => CreateDefault(config, secrets, problems, null);

        static (ILlmClient Client, string Model) CreateDefault(Config config, SecretStore secrets, List<string> problems, string task)
        {
            var ai = config.Ai;
            var model = ModelFor(ai);
            if (string.IsNullOrWhiteSpace(model)) problems.Add("No hay modelo de IA elegido (Configuración › IA › Listar modelos).");

            try { return (LlmClientFactory.Create(ai.Provider, ai.LmStudioUrl, secrets.Get(SecretFor(ai.Provider)), ai.LmStudioOptions(task)), model); }
            catch (LlmException ex)
            {
                problems.Add(ex.Message + " (Configuración › IA)");
                return (null, null);
            }
        }
    }
}
