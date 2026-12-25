using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Ai;

namespace Anaquel
{
    /// <summary>The jobs that can have their own model.</summary>
    internal static class AiTasks
    {
        public const string Summary = "summary";
        public const string Translate = "translate";
        public const string Ask = "ask";

        public static readonly string[] All = { Summary, Translate, Ask };

        public static string Label(string task) =>
            task == Summary ? "Resumir (feeds, documentos y audios)" : task == Translate ? "Traducir (feeds y documentos)" : "Preguntar a tus documentos";
    }

    /// <summary>"Provider|model" strings: one model of one provider.</summary>
    internal static class AiModels
    {
        public static string Spec(string provider, string model) => provider + "|" + model;

        public static bool TryParse(string spec, out string provider, out string model)
        {
            provider = model = "";
            var bar = (spec ?? "").IndexOf('|');
            if (bar <= 0 || bar == spec.Length - 1) return false;
            provider = spec.Substring(0, bar);
            model = spec.Substring(bar + 1);
            return provider == LlmClientFactory.LmStudio || provider == LlmClientFactory.Gemini || provider == LlmClientFactory.Claude;
        }

        public static string ProviderName(string provider) =>
            provider == LlmClientFactory.Gemini ? "Gemini" : provider == LlmClientFactory.Claude ? "Claude" : "LM Studio";

        public static string Label(string spec) => TryParse(spec, out var provider, out var model) ? ProviderName(provider) + " · " + model : spec;

        /// <summary>
        /// The models to pick from: the one chosen for each provider (a cloud provider offers hundreds, so only the ones in use), every local
        /// LM Studio model, and the ones added by hand. No duplicates.
        /// </summary>
        public static List<string> Candidates(string lmStudioModel, string geminiModel, string claudeModel, IEnumerable<string> local, IEnumerable<string> extra)
        {
            var specs = new List<string>();
            void Add(string spec) { if (TryParse(spec, out _, out _) && !specs.Contains(spec, StringComparer.Ordinal)) specs.Add(spec); }
            if (!string.IsNullOrWhiteSpace(lmStudioModel)) Add(Spec(LlmClientFactory.LmStudio, lmStudioModel.Trim()));
            foreach (var m in local ?? Enumerable.Empty<string>()) Add(Spec(LlmClientFactory.LmStudio, m));
            if (!string.IsNullOrWhiteSpace(geminiModel)) Add(Spec(LlmClientFactory.Gemini, geminiModel.Trim()));
            if (!string.IsNullOrWhiteSpace(claudeModel)) Add(Spec(LlmClientFactory.Claude, claudeModel.Trim()));
            foreach (var spec in extra ?? Enumerable.Empty<string>()) Add(spec);
            return specs;
        }
    }

    /// <summary>
    /// The model of a task with the default one behind it: if the task's model cannot answer (LM Studio is off, a key was removed) the same
    /// request goes to the default model, the problem is logged once, and the rest of that run stays on the default instead of waiting for
    /// timeouts again. With <c>confirm</c> (Configuración › IA, on by default) the user is asked first, once per run: the default may be a paid
    /// cloud model. Saying no fails the request with the task model's error; later requests of the run try the task model again but do not ask.
    /// </summary>
    internal sealed class FallbackLlmClient : ILlmClient, ISubstitutingLlmClient
    {
        readonly ILlmClient _primary, _fallback;
        readonly string _fallbackModel;
        readonly Func<string, Task<bool>> _confirm;
        readonly object _gate = new object();
        Task<bool> _decision; // the answer of the one question of this run (null = not asked yet)
        volatile bool _failed;

        public FallbackLlmClient(ILlmClient primary, ILlmClient fallback, string fallbackModel, Func<string, Task<bool>> confirm = null)
        {
            _primary = primary;
            _fallback = fallback;
            _fallbackModel = fallbackModel;
            _confirm = confirm;
        }

        public string DisplayName => _failed ? _fallback.DisplayName : _primary.DisplayName;

        public int MaxInputChars => Math.Min(_primary.MaxInputChars, _fallback.MaxInputChars);

        public string ModelUsed(string requested) => _failed ? _fallbackModel : requested;

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => _primary.ListModelsAsync(ct);

        public async Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
        {
            if (!_failed)
            {
                try { return await _primary.CompleteAsync(system, prompt, model, temperature, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    var primary = _primary.DisplayName + " · " + model;
                    var fallback = _fallback.DisplayName + " · " + _fallbackModel;
                    if (_confirm != null)
                    {
                        Task<bool> decision;
                        lock (_gate)
                        {
                            if (_decision == null) AppLog.Warn("El modelo de la tarea (" + primary + ") no respondió (" + ex.Message + "); se pregunta si usar el de por defecto (" + fallback + ")");
                            decision = _decision ?? (_decision = _confirm(
                                "El modelo de la tarea (" + primary + ") no responde:\n" + ex.Message +
                                "\n\n¿Seguir con el modelo por defecto (" + fallback + ")?"));
                        }
                        if (!await decision)
                            throw new LlmException("El modelo " + primary + " no respondió (" + ex.Message + ") y se decidió no usar el de por defecto.", ex);
                    }
                    if (!_failed) AppLog.Warn("El modelo de la tarea (" + primary + ") no respondió (" + ex.Message + "); se usa el modelo por defecto (" + fallback + ")");
                    _failed = true;
                }
            }
            return await _fallback.CompleteAsync(system, prompt, _fallbackModel, temperature, ct);
        }
    }
}