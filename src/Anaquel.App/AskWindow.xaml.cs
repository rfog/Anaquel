using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Anaquel.Ai;
using Anaquel.Search;

namespace Anaquel
{
    /// <summary>"Preguntar a tus documentos": the answer of the language model, built only from passages of the indexed documents, with its sources.</summary>
    internal sealed partial class AskWindow : Window
    {
        sealed class ScopeChoice
        {
            public string Name;
            public List<IndexDefinition> Definitions;

            /// <summary>Folder inside the base (relative, "A/sub") when the choice is a folder and its subfolders.</summary>
            public string Prefix;

            /// <summary>The files chosen in the main window: the question is about them, with no search.</summary>
            public List<string> Files;
            public override string ToString() => Name;
        }

        readonly Config _config;
        readonly SecretStore _secrets;
        readonly IndexService _index;
        readonly Action<string> _saved;
        readonly Func<Tuple<string, string, int>> _where; // open base, open folder (absolute), and the scope chosen in the main window (0 all, 1 base, 2 folder)
        CancellationTokenSource _cts;
        string _question = "";
        string _answer = "";
        string _model = "";
        List<AskSource> _sources = new List<AskSource>();

        public AskWindow(Config config, SecretStore secrets, IndexService index, Action<string> saved, Func<Tuple<string, string, int>> where = null)
        {
            InitializeComponent();
            _config = config;
            _secrets = secrets;
            _index = index;
            _saved = saved;
            _where = where;

            FillScopes();
            AskButton.Click += async (_, __) => await AskAsync();
            QuestionBox.PreviewKeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await AskAsync(); }
            };
            OpenButton.Click += (_, __) => OpenSelected();
            SourcesList.MouseDoubleClick += (_, __) => OpenSelected();
            RevealButton.Click += (_, __) =>
            {
                if (SourcesList.SelectedItem is AskSource s && File.Exists(s.FullPath)) Process.Start("explorer.exe", "/select,\"" + s.FullPath + "\"");
            };
            SaveButton.Click += (_, __) => SaveNote();
            Closed += (_, __) => _cts?.Cancel();
            Loaded += async (_, __) =>
            {
                QuestionBox.Focus();
                try
                {
                    await AnswerView.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
                    var dark = ThemeService.IsDark(_config.Theme);
                    AnswerView.DefaultBackgroundColor = dark ? System.Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E) : System.Drawing.Color.White;
                    AnswerView.CoreWebView2.Profile.PreferredColorScheme = dark ? Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark : Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
                    // Links in an answer must not replace it
                    AnswerView.CoreWebView2.NavigationStarting += (s, e) =>
                    {
                        if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch (Exception) { } }
                    };
                    if (_answer.Length > 0) ShowAnswer(_answer);
                }
                catch (Exception ex) { App.Log("AskWindow WebView", ex); StatusText.Text = "No se pudo iniciar el visor de respuestas: " + ex.Message; }
            };
            StatusText.Text = "Escribe la pregunta y pulsa «Preguntar».";
        }

        void FillScopes()
        {
            var withIndex = _index.Definitions(_config).Where(d => _index.MetadataFor(d) != null).ToList();
            var choices = new List<ScopeChoice> { new ScopeChoice { Name = "Todos los índices", Definitions = withIndex } };
            choices.AddRange(withIndex.Select(d => new ScopeChoice { Name = d.Name, Definitions = new List<IndexDefinition> { d } }));

            // The folder open in the main window (and its subfolders), as one more place to look
            var where = _where?.Invoke();
            ScopeChoice folderChoice = null;
            if (where != null && !string.IsNullOrEmpty(where.Item1) && !string.IsNullOrEmpty(where.Item2))
            {
                var root = withIndex.FirstOrDefault(d => string.Equals(d.BaseRoot, where.Item1, StringComparison.OrdinalIgnoreCase));
                var prefix = root == null || FileOps.SamePath(where.Item1, where.Item2) || !FileOps.IsSameOrInside(where.Item2, where.Item1)
                    ? null : where.Item2.Substring(where.Item1.TrimEnd((char)92).Length).Trim((char)92, (char)47).Replace((char)92, (char)47);
                if (prefix != null)
                {
                    folderChoice = new ScopeChoice { Name = "Carpeta abierta: " + prefix.Replace((char)47, (char)92) + " (y subcarpetas)", Definitions = new List<IndexDefinition> { root }, Prefix = prefix };
                    choices.Insert(1, folderChoice);
                }
            }
            ScopeBox.ItemsSource = choices;

            // Start where the main window is searching: the folder, the base, or everything
            ScopeChoice start = choices[0];
            if (where != null && where.Item3 == 2 && folderChoice != null) start = folderChoice;
            else if (where != null && where.Item3 >= 1) start = choices.FirstOrDefault(c => c.Prefix == null && c.Definitions.Count == 1 && string.Equals(c.Definitions[0].BaseRoot, where.Item1, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            ScopeBox.SelectedItem = start;
        }

        /// <summary>Makes "the selected files" the place to look, with the selection of the main window as it is now.</summary>
        public void UseSelection(List<string> files)
        {
            var choices = ((IEnumerable<object>)ScopeBox.ItemsSource).Cast<ScopeChoice>().Where(c => c.Files == null).ToList();
            var choice = new ScopeChoice { Name = "Los " + files.Count + " fichero(s) seleccionados" + (files.Count == 1 ? ": " + System.IO.Path.GetFileName(files[0]) : ""), Definitions = new List<IndexDefinition>(), Files = files };
            choices.Insert(0, choice);
            ScopeBox.ItemsSource = choices;
            ScopeBox.SelectedItem = choice;
            StatusText.Text = "Pregunta sobre los ficheros seleccionados.";
            QuestionBox.Focus();
        }

        async Task AskAsync()
        {
            // While it works, the same button cancels
            if (_cts != null) { _cts.Cancel(); return; }

            var question = QuestionBox.Text.Trim();
            if (question.Length == 0) { StatusText.Text = "Escribe primero la pregunta."; return; }
            var choice = ScopeBox.SelectedItem as ScopeChoice;
            var scope = choice?.Definitions ?? new List<IndexDefinition>();
            if (choice?.Files == null && scope.Count == 0) { StatusText.Text = "No hay ningún índice creado: créalos desde «Índices…»."; return; }

            var problems = new List<string>();
            var (client, model) = AiSetup.Create(_config, _secrets, problems, AiTasks.Ask);
            if (client == null || problems.Count > 0) { StatusText.Text = string.Join(" ", problems); return; }

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            AskButtonText.Text = "Cancelar";
            Busy.Visibility = Visibility.Visible;
            SaveButton.IsEnabled = false;
            var started = Stopwatch.StartNew();
            try
            {
                var budget = Math.Max(4000, Math.Min(client.MaxInputChars - 3500, 22000));
                var context = choice?.Files != null
                    ? await AskService.BuildForFilesAsync(_index, choice.Files, question, budget, _config.Ai.Language, client, model, m => StatusText.Text = m, ct)
                    : await AskService.BuildAsync(_index, scope, question, budget, _config.Ai.Language, client, model, m => StatusText.Text = m, ct, choice?.Prefix);
                var terms = context.Groups.Count == 0 && choice?.Files != null ? "los documentos completos" : AskService.DescribeTerms(context.Groups);
                AppLog.Info("Preguntar: " + (choice?.Files != null ? "sobre " + choice.Files.Count + " fichero(s) seleccionados, " : "") + "términos " + (context.Expanded ? "del modelo" : "de la pregunta") + ": " + terms);
                if (context.Skipped.Count > 0) AppLog.Warn("Preguntar a la selección: sin texto " + string.Join(", ", context.Skipped));
                if (context.Sources.Count == 0)
                {
                    _sources = new List<AskSource>();
                    SourcesList.ItemsSource = null;
                    ShowAnswer(choice?.Files != null
                        ? "Los ficheros seleccionados no tienen texto del que responder" + (context.Skipped.Count > 0 ? " (" + string.Join(", ", context.Skipped.Take(5)) + "). Si son escaneados, pásales antes OCR." : ".")
                        : context.Groups.Count == 0
                        ? "La pregunta no tiene palabras que buscar. Prueba con una pregunta más concreta."
                        : "No he encontrado documentos relacionados con **" + terms + "** en los índices elegidos. Prueba con otras palabras o comprueba que los índices están al día.");
                    StatusText.Text = "Sin resultados en los índices.";
                    return;
                }

                SourcesList.ItemsSource = _sources = context.Sources;
                var chars = context.Sources.Sum(s => s.Passages.Sum(p => p.Length));
                AppLog.Info("Preguntar: «" + question + "» → " + context.Sources.Count + " documento(s), " + chars + " caracteres, con " + client.DisplayName + " (" + model + ")");
                StatusText.Text = "Preguntando a " + client.DisplayName + " (" + model + ") con " + context.Sources.Count + " documento(s) · buscado: " + terms;

                var answer = await client.CompleteAsync(context.System, context.Prompt, model, Math.Min(_config.Ai.Temperature, 0.3), ct);
                ct.ThrowIfCancellationRequested();
                answer = Regex.Replace(answer ?? "", "<think>.*?</think>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase).Trim();
                if (answer.Length == 0) { StatusText.Text = "El modelo no devolvió ninguna respuesta."; return; }

                _question = question;
                _answer = answer;
                _model = LlmModels.Used(client, model);
                ShowAnswer(answer);
                SaveButton.IsEnabled = true;
                StatusText.Text = "Respuesta de " + client.DisplayName + " (" + _model + ") en " + started.Elapsed.TotalSeconds.ToString("0") + " s · buscado: " + terms + " · los números entre corchetes son los documentos de la derecha.";
            }
            catch (OperationCanceledException) { StatusText.Text = "Cancelado."; }
            catch (Exception ex)
            {
                App.Log("Preguntar", ex);
                StatusText.Text = "No se pudo responder: " + ex.Message;
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                AskButtonText.Text = "Preguntar";
                Busy.Visibility = Visibility.Collapsed;
                if (_answer.Length > 0) SaveButton.IsEnabled = true;
            }
        }

        void ShowAnswer(string markdown)
        {
            _answer = _answer.Length == 0 || markdown == _answer ? markdown : _answer;
            if (AnswerView.CoreWebView2 == null) return;
            AnswerView.CoreWebView2.NavigateToString(Anaquel.Feeds.MarkdownView.ToPage(markdown, string.IsNullOrEmpty(_question) ? "Respuesta" : _question, _config.MarkdownCss));
        }

        void OpenSelected()
        {
            if (!(SourcesList.SelectedItem is AskSource s)) return;
            if (!File.Exists(s.FullPath)) { StatusText.Text = "El fichero ya no existe: " + s.FullPath; return; }
            try { Process.Start(new ProcessStartInfo(s.FullPath) { UseShellExecute = true }); }
            catch (Exception ex) { StatusText.Text = "No se pudo abrir: " + ex.Message; }
        }

        void SaveNote()
        {
            if (_answer.Length == 0) { StatusText.Text = "No hay respuesta que guardar."; return; }
            try
            {
                Directory.CreateDirectory(Config.InboxPath);
                var title = _question.Length > 60 ? _question.Substring(0, 60) : _question;
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, DateTime.Now.ToString("yyyy-MM-dd") + " - " + FileNames.Sanitize(title) + ".md"), false);

                // Temp file + rename, like every other note, so a sync client never sees it half written
                var temp = Path.Combine(Config.Dir, "temp");
                Directory.CreateDirectory(temp);
                var staging = Path.Combine(temp, "~" + Guid.NewGuid().ToString("N") + ".md");
                File.WriteAllText(staging, AskService.ToNote(_question, _answer, _sources, _model), new UTF8Encoding(false));
                File.Move(staging, target);
                CacheMirror.Copy(_config.CacheFolder, target, false);
                AppLog.Info("Preguntar: respuesta guardada en " + target);
                StatusText.Text = "Guardada en el Inbox: " + Path.GetFileName(target);
                _saved?.Invoke(target);
            }
            catch (Exception ex)
            {
                App.Log("Preguntar.Guardar", ex);
                StatusText.Text = "No se pudo guardar: " + ex.Message;
            }
        }
    }
}
