using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Anaquel.Audio;

namespace Anaquel
{
    internal sealed class AudioItem : INotifyPropertyChanged
    {
        string _state = "";
        bool _checked, _busy;

        string _path;
        public string Path { get => _path; set { _path = value; Raise(nameof(Path)); Raise(nameof(Name)); } }
        public string Name => System.IO.Path.GetFileName(Path);
        public string Size { get; set; }
        public string State { get => _state; set { _state = value; Raise(nameof(State)); } }
        public bool Checked { get => _checked; set { _checked = value; Raise(nameof(Checked)); } }
        public bool Busy { get => _busy; set { _busy = value; Raise(nameof(CanCheck)); } }
        public bool CanCheck => !_busy;

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Audios of the input folder, processed one after another; the results land in the Inbox.</summary>
    internal sealed partial class AudioWindow : Window
    {
        readonly Config _config;
        readonly SecretStore _secrets;
        readonly Action _openSettings;
        readonly ObservableCollection<AudioItem> _items = new ObservableCollection<AudioItem>();
        CancellationTokenSource _cts;

        public bool IsBusy => _cts != null;

        public AudioWindow(Config config, SecretStore secrets, Action openSettings)
        {
            InitializeComponent();
            _config = config;
            _secrets = secrets;
            _openSettings = openSettings;
            FileList.ItemsSource = _items;

            ProcessButton.Click += async (_, __) => await ProcessCheckedAsync();
            CancelButton.Click += (_, __) => { _cts?.Cancel(); CancelButton.IsEnabled = false; Log("Cancelando…"); };
            RefreshButton.Click += (_, __) => Reload();
            AllButton.Click += (_, __) =>
            {
                var all = _items.Any(i => !i.Checked);
                foreach (var item in _items.Where(i => i.CanCheck)) item.Checked = all;
            };
            OpenInputButton.Click += (_, __) =>
            {
                var folder = _config.Audio.InputFolder;
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)) Process.Start("explorer.exe", "\"" + folder + "\"");
            };
            SettingsButton.Click += (_, __) => { _openSettings(); Reload(); };
            Activated += (_, __) => { if (!IsBusy) Reload(); };
            Closing += (_, e) =>
            {
                if (!IsBusy) return;
                if (MessageBox.Show(this, "Hay audios procesándose. ¿Cancelar y cerrar?", "Audio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                _cts?.Cancel();
            };
            Reload();
        }

        /// <summary>Adds the audios that are not in the list yet (used by drag and drop from the main window too).</summary>
        public void Reload()
        {
            var folder = _config.Audio.InputFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                _items.Clear();
                InfoText.Text = "Elige la carpeta de entrada de audios en Configuración › Audio.";
                return;
            }

            InfoText.Text = "Entrada: " + folder + "  —  los resultados se guardan en el Inbox.";
            var files = Directory.GetFiles(folder).Where(AudioFileTypes.IsAudio).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var stale in _items.Where(i => !files.Contains(i.Path, StringComparer.OrdinalIgnoreCase) && !i.Busy).ToList()) _items.Remove(stale);
            foreach (var file in files.Where(f => !_items.Any(i => string.Equals(i.Path, f, StringComparison.OrdinalIgnoreCase))))
                _items.Add(new AudioItem { Path = file, Size = IndexStorage.FormatSize(new FileInfo(file).Length), Checked = true });
        }

        void Log(string message)
        {
            var line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
            AppLog.Info("Audio: " + message);
        }

        /// <summary>Problems that would make the run fail, found before starting anything.</summary>
        List<string> Validate(AudioTools tools, List<string> problems)
        {
            var a = _config.Audio;
            if (!a.CleanNoise && !a.Transcribe && !a.Summarize) problems.Add("No hay ningún paso activado (Configuración › Audio).");
            if (tools.Ffmpeg == null) problems.Add("Falta ffmpeg (Configuración › Audio › Descargar herramientas).");
            if (a.CleanNoise && tools.DeepFilter == null) problems.Add("Falta deep-filter (Configuración › Audio › Descargar herramientas).");
            if ((a.Transcribe || a.Summarize) && !tools.ModelExists) problems.Add("Falta el modelo de Whisper: " + tools.ModelPath);
            return problems;
        }

        async Task ProcessCheckedAsync()
        {
            var chosen = _items.Where(i => i.Checked && i.CanCheck).ToList();
            if (chosen.Count == 0) { StepText.Text = "Marca primero uno o más audios."; return; }

            var a = _config.Audio;
            var tools = AudioTools.Locate(Config.Dir, a.ToolsFolder, a.WhisperModelFile);
            var problems = Validate(tools, new List<string>());

            AudioJobOptions template = new AudioJobOptions();
            if (a.Summarize)
            {
                var (client, model) = AiSetup.Create(_config, _secrets, problems, AiTasks.Summary);
                template.Llm = client;
                template.LlmModel = model;
            }
            if (problems.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", problems), "Audio");
                return;
            }

            if (MessageBox.Show(this,
                    "Se procesarán " + chosen.Count + " audio(s). Los resultados irán al Inbox y cada original se moverá a la Papelera de reciclaje solo si todos los pasos terminan bien.",
                    "Audio", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;

            _cts = new CancellationTokenSource();
            ProcessButton.IsEnabled = false;
            CancelButton.IsEnabled = true;
            foreach (var item in chosen) { item.State = "en cola"; item.Busy = true; }

            var ok = 0;
            var failed = 0;
            try
            {
                foreach (var item in chosen)
                {
                    if (_cts.IsCancellationRequested) { item.State = "cancelado"; continue; }
                    var started = DateTime.Now;
                    item.State = "procesando…";
                    Log("— " + item.Name);
                    try
                    {
                        await RunOneAsync(item, template, tools, _cts.Token);
                        item.State = "✔ " + (DateTime.Now - started).ToString(@"mm\:ss");
                        ok++;
                    }
                    catch (OperationCanceledException) { item.State = "cancelado"; Log("Cancelado. El original se conserva."); }
                    catch (Exception ex)
                    {
                        item.State = "✘ error";
                        failed++;
                        Log("ERROR: " + ex.Message + " — el original se conserva.");
                        AppLog.Error("Audio " + item.Path, ex);
                    }
                    finally { item.Busy = false; item.Checked = false; }
                }
            }
            finally
            {
                foreach (var item in chosen) item.Busy = false;
                _cts.Dispose();
                _cts = null;
                ProcessButton.IsEnabled = true;
                CancelButton.IsEnabled = false;
                StepText.Text = "Terminado: " + ok + " correcto(s)" + (failed > 0 ? ", " + failed + " con error" : "") + ".";
                Progress.Value = 0;
                Reload();
            }
        }

        async Task RunOneAsync(AudioItem item, AudioJobOptions template, AudioTools tools, CancellationToken ct)
        {
            var a = _config.Audio;
            Directory.CreateDirectory(Config.InboxPath);
            var temp = Path.Combine(Config.Dir, "temp");
            Directory.CreateDirectory(temp);

            // An audio without a number takes the next one of the processed-audio folder (only when an m4a will be deposited there)
            if (a.CleanNoise && !string.IsNullOrWhiteSpace(a.ProcessedFolder))
            {
                var numbered = await Task.Run(() => AudioNumbering.EnsureNumbered(item.Path, a.ProcessedFolder, m => Dispatcher.BeginInvoke(new Action(() => Log(m)))), ct);
                if (!string.Equals(numbered, item.Path, StringComparison.OrdinalIgnoreCase)) item.Path = numbered;
            }

            var job = new AudioJobOptions
            {
                InputPath = item.Path,
                TempRoot = temp,
                Tools = tools,
                CleanNoise = a.CleanNoise,
                Transcribe = a.Transcribe,
                Summarize = a.Summarize,
                OutputFolder = Config.InboxPath,
                Language = a.Language,
                Llm = template.Llm,
                LlmModel = template.LlmModel,
                Temperature = _config.Ai.Temperature,
                SummaryPrompt = a.SummaryPrompt,
                OutputWritten = path =>
                {
                    var isAudio = string.Equals(Path.GetExtension(path), ".m4a", StringComparison.OrdinalIgnoreCase);
                    if (!isAudio || a.CacheCleanAudio) CacheMirror.Copy(_config.CacheFolder, path, true);
                    // The cleaned audio is also filed in the library folder (never overwriting: a repeated name gets "(2)")
                    if (isAudio) CacheMirror.Copy(a.ProcessedFolder, path, false);
                },
            };

            var progress = new Progress<AudioProgress>(p =>
            {
                StepText.Text = item.Name + " — " + p.Step + (p.StepCount > 0 ? "  (" + p.StepNumber + "/" + p.StepCount + ")" : "");
                var within = p.Fraction ?? 0;
                Progress.Value = p.StepCount == 0 ? 0 : Math.Min(1, (Math.Max(0, p.StepNumber - 1) + within) / p.StepCount);
            });

            // The pipeline reports from worker threads
            var result = await Task.Run(() => AudioPipeline.RunAsync(job, progress, m => Dispatcher.BeginInvoke(new Action(() => Log(m))), ct), ct);
            Log("Terminado: " + result.Outputs.Count + " fichero(s) en el Inbox.");

            // Only a fully successful run gets here; the original goes to the Recycle Bin, never deleted for good
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                Log("Original enviado a la Papelera.");
            }
            catch (Exception ex)
            {
                Log("No se pudo enviar el original a la Papelera: " + ex.Message);
                AppLog.Warn("Audio: papelera " + item.Path, ex);
            }
        }
    }
}
