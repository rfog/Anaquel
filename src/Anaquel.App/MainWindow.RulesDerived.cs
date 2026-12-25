using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Ai;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>A pending «make a document from this file» of a rule (OCR, summary, translation).</summary>
    internal sealed class DeriveJob
    {
        public string Rule;
        public string Action;
        /// <summary>The file as it stands when the job runs: a later rule of the same chain may have moved or renamed it.</summary>
        public string Path;
        public string Origin;
        /// <summary>Where the new document goes; null = next to the original.</summary>
        public string Folder;
    }

    /// <summary>
    /// The rule actions that make a new document from a file and leave the file alone: <b>OCR a PDF</b>, <b>Resumir</b>, <b>Traducir (mismo formato)</b> and <b>Transcribir</b>.
    /// They are slow (recognition, language model, Whisper), so the rules only queue them and they run afterwards, one at a time, in the background, reporting in the status bar.
    /// Each result is related to the file it came from (<see cref="DocRelations"/>).
    /// </summary>
    public partial class MainWindow
    {
        readonly SemaphoreSlim _deriveGate = new SemaphoreSlim(1, 1);

        sealed class DeriveResult
        {
            public string Path;
            public string Skipped; // why nothing was made (not an error)
        }

        async Task RunDerivedJobsAsync(List<DeriveJob> jobs)
        {
            await _deriveGate.WaitAsync();
            var created = new List<string>();
            var notes = new List<string>();
            try
            {
                var progress = new Progress<string>(m => Status.Text = m);
                for (var i = 0; i < jobs.Count; i++)
                {
                    var job = jobs[i];
                    var name = System.IO.Path.GetFileName(job.Path);
                    var label = RuleEngine.ActionLabel(job.Action) + " «" + name + "» (" + (i + 1) + "/" + jobs.Count + ", regla «" + job.Rule + "»)";
                    try
                    {
                        if (!File.Exists(job.Path)) { notes.Add(name + ": el fichero ya no está"); continue; }
                        Status.Text = label + "…";
                        DeriveResult result;
                        if (job.Action == "Ocr") result = await DeriveOcrAsync(job, progress);
                        else if (job.Action == "Summarize") result = await DeriveSummaryAsync(job, progress);
                        else if (job.Action == "Transcribe") result = await DeriveTranscriptionAsync(job, progress);
                        else result = await DeriveTranslationAsync(job, progress);

                        if (result.Path == null) { notes.Add(name + ": " + result.Skipped); AppLog.Info("Regla «" + job.Rule + "» (" + job.Action + "): " + name + " omitido: " + result.Skipped); continue; }
                        CacheMirror.Copy(_config.CacheFolder, result.Path, false);
                        DocRelations.Add(result.Path, job.Path, job.Action == "Ocr" ? "ocr" : job.Action == "Summarize" ? "resumen" : job.Action == "Transcribe" ? "transcripción" : "traducción");
                        AppLog.Info("Regla «" + job.Rule + "» (" + job.Action + "): " + job.Path + " → " + result.Path);
                        created.Add(result.Path);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Regla «" + job.Rule + "» (" + job.Action + ") falló con «" + name + "»: " + ex.Message);
                        notes.Add(name + ": " + ex.Message);
                    }
                }
            }
            finally { _deriveGate.Release(); }

            if (created.Count > 0)
            {
                _ = IndexAfterTransferAsync(created.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
                RefreshTreeFolders(created.Select(System.IO.Path.GetDirectoryName).Distinct().ToArray());
                _ = _list.RefreshAsync();
            }
            Status.Text = "Reglas: " + (created.Count > 0 ? created.Count + " documento(s) creado(s)" : "no se creó ningún documento") + (notes.Count > 0 ? " — " + string.Join("; ", notes) : ".");
        }

        string DeriveFolder(DeriveJob job)
        {
            var folder = job.Folder ?? System.IO.Path.GetDirectoryName(job.Path);
            Directory.CreateDirectory(folder);
            return folder;
        }

        async Task<DeriveResult> DeriveOcrAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            if (!(OcrService.IsPdf(file) || OcrService.IsImage(file))) return new DeriveResult { Skipped = "no es un PDF ni una imagen" };
            if (!OcrService.Languages().Any(l => l.Installed)) throw new InvalidOperationException("Windows no tiene ningún idioma de OCR instalado (Configuración › OCR)");

            // A PDF that already has its text gains nothing from being recognised again
            if (OcrService.IsPdf(file))
            {
                var existing = await Task.Run(() => ReadDocumentText(file));
                if (existing != null && existing.Trim().Length > 200) return new DeriveResult { Skipped = "ya tiene texto" };
            }

            var target = FileOps.UniquePath(System.IO.Path.Combine(DeriveFolder(job), Anaquel.Search.FileNames.Sanitize(System.IO.Path.GetFileNameWithoutExtension(file)) + " - OCR.pdf"), false);
            var outcome = await _ocr.MakeSearchablePdfAsync(file, target, progress, CancellationToken.None);
            if (outcome.Text.Length == 0) { try { File.Delete(target); } catch (IOException) { } return new DeriveResult { Skipped = "no se reconoció texto" }; }
            return new DeriveResult { Path = target };
        }

        async Task<DeriveResult> DeriveSummaryAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            var text = await Task.Run(() => ReadDocumentText(file));
            if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 200) return new DeriveResult { Skipped = "no tiene texto suficiente para resumir" };

            var problems = new List<string>();
            var created = AiSetup.Create(_config, _secrets, problems, AiTasks.Summary);
            if (created.Client == null || problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));

            var entry = DocumentEntry(file, text);
            var outcome = await FeedSummarizer.GenerateAsync(created.Client, created.Model, _config.SummaryPrompt, _config.Ai.Temperature, _config.Ai.Language,
                entry, CancellationToken.None, message => progress.Report(message));
            if (outcome.Markdown == null) return new DeriveResult { Skipped = outcome.Status };

            var saved = FeedSummaryStore.Save(_config, entry, outcome.Markdown, System.IO.Path.GetFileNameWithoutExtension(file) + " - resumen", null, DeriveFolder(job));
            return new DeriveResult { Path = saved };
        }

        /// <summary>Audio a rule can transcribe: phone voice memos (m4a, WhatsApp's opus/ogg, Android's amr/3gp), recordings and the sound of a video.</summary>
        static readonly HashSet<string> TranscribableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".m4a", ".mp3", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wma", ".webm", ".caf", ".amr", ".3gp", ".m4b", ".mp4", ".mov", ".mkv",
        };

        /// <summary>
        /// The audio's words as «nombre.md» (Whisper, in this computer), related to it as its transcription. Any format ffmpeg reads is turned into the 16 kHz
        /// mono WAV Whisper wants, in a temporary folder. With «… y poner también un resumen» of Configuración › Audio, the AI's summary goes first, as in the notes.
        /// </summary>
        async Task<DeriveResult> DeriveTranscriptionAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            if (!TranscribableExtensions.Contains(System.IO.Path.GetExtension(file))) return new DeriveResult { Skipped = "no es un audio" };
            // An audio note transcribes itself when it is saved; a rule over the Inbox would see it arrive too
            if (_transcribing.Contains(file)) return new DeriveResult { Skipped = "ya se está transcribiendo" };
            if (DocRelations.DerivativesOf(file).Any(d => d.Value == "transcripción")) return new DeriveResult { Skipped = "ya tiene su transcripción" };

            var audio = _config.Audio;
            var tools = Anaquel.Audio.AudioTools.Locate(Config.Dir, audio.ToolsFolder, audio.WhisperModelFile);
            if (!tools.ModelExists) throw new InvalidOperationException("falta el modelo de Whisper (Configuración › Audio › Descargar herramientas)");
            if (tools.Ffmpeg == null) throw new InvalidOperationException("falta ffmpeg (Configuración › Audio › Descargar herramientas)");

            var work = System.IO.Path.Combine(Config.Dir, "temp", "transcribir-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            _transcribing.Add(file);
            try
            {
                progress.Report("Preparando «" + System.IO.Path.GetFileName(file) + "» para transcribir…");
                var seconds = await Anaquel.Audio.ProcessRunner.ProbeDurationAsync(tools.Ffmpeg, file, CancellationToken.None);
                var wav16 = System.IO.Path.Combine(work, "audio16.wav");
                var exit = await Anaquel.Audio.ProcessRunner.RunAsync(tools.Ffmpeg,
                    new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", file, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 },
                    line => AppLog.Info("Transcripción, ffmpeg: " + line), CancellationToken.None);
                if (exit != 0 || !File.Exists(wav16)) return new DeriveResult { Skipped = "ffmpeg no pudo leer el audio (código " + exit + ")" };

                var md = await WriteTranscriptionAsync(file, wav16, seconds, DeriveFolder(job), "Transcripción — " + System.IO.Path.GetFileNameWithoutExtension(file), audio.SummarizeNotes, progress);
                return md != null ? new DeriveResult { Path = md } : new DeriveResult { Skipped = "no tiene palabras que transcribir" };
            }
            finally
            {
                _transcribing.Remove(file);
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        async Task<DeriveResult> DeriveTranslationAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            var problems = new List<string>();
            var created = AiSetup.Create(_config, _secrets, problems, AiTasks.Translate);
            if (created.Client == null || problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));

            var profile = _feeds.CurrentProfile;
            var css = await _feeds.LoadCssAsync(profile, _cssOverride);
            var translation = await TranslateFileAsync(file, created.Client, created.Model, css, profile, DeriveFolder(job), CancellationToken.None, message => progress.Report(message));
            return translation.Path != null ? new DeriveResult { Path = translation.Path } : new DeriveResult { Skipped = translation.Problem };
        }
    }
}
