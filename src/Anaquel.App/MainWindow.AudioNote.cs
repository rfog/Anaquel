using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using NAudio.Wave;

namespace Anaquel
{
    /// <summary>
    /// «Grabar nota de audio» (button of the top bar): a small window records the microphone while it is open; closing it saves
    /// «NotaAudio - yyyy-MM-dd HH.mm.ss.wav» in the Inbox (16 kHz mono WAV, small and what Whisper reads). The rail's audio button is the other thing:
    /// processing the audios of the input folder.
    /// </summary>
    public partial class MainWindow
    {
        AudioNoteWindow _audioNote;

        void InitAudioNote()
        {
            AudioNoteButton.Click += (_, __) => RecordAudioNote();
        }

        void RecordAudioNote()
        {
            if (_audioNote != null) { _audioNote.Activate(); return; }
            try
            {
                if (WaveInEvent.DeviceCount == 0) { Status.Text = "No hay ningún micrófono disponible."; return; }
                var folder = Path.Combine(Config.Dir, "temp");
                Directory.CreateDirectory(folder);
                var temp = Path.Combine(folder, "~nota-" + Guid.NewGuid().ToString("N") + ".wav");

                _audioNote = new AudioNoteWindow(temp, FinishAudioNote) { Owner = this };
                _audioNote.Closed += (_, __) => _audioNote = null;
                _audioNote.Show();
                App.Info("Nota de audio: grabando");
            }
            catch (Exception ex)
            {
                _audioNote = null;
                App.Log("RecordAudioNote", ex);
                Status.Text = "No se pudo empezar a grabar: " + ex.Message;
            }
        }

        void FinishAudioNote(string temp, TimeSpan duration, bool discard)
        {
            try
            {
                if (discard || duration < TimeSpan.FromSeconds(1))
                {
                    File.Delete(temp);
                    Status.Text = discard ? "Nota de audio descartada." : "Grabación demasiado corta: no se guardó.";
                    App.Info("Nota de audio: " + (discard ? "descartada" : "demasiado corta"));
                    return;
                }

                Directory.CreateDirectory(Config.InboxPath);
                var name = "NotaAudio - " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + ".wav";
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, name), false);
                File.Move(temp, target); // the temporary file is in the profile: a rename inside the Inbox's volume is not guaranteed, so Move copes with both
                CacheMirror.Copy(_config.CacheFolder, target, false);
                Status.Text = "Nota de audio guardada en el Inbox: " + Path.GetFileName(target) + " (" + (int)duration.TotalSeconds + " s).";
                App.Info("Nota de audio: " + target + " (" + (int)duration.TotalSeconds + " s)");
                _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(target, target) }, false);

                if (_config.Audio.TranscribeNotes) { var transcription = TranscribeAudioNoteAsync(target, duration); }
            }
            catch (Exception ex)
            {
                App.Log("FinishAudioNote", ex);
                Status.Text = "No se pudo guardar la nota de audio: " + ex.Message + " (queda en " + temp + ")";
            }
        }

        /// <summary>
        /// The words of the note, as «NotaAudio - fecha.md» next to it (Whisper reads the WAV as it is: it is already 16 kHz mono), related to the audio as its
        /// transcription; with «Resumir también» a summary of the AI model goes before the text. The audio is kept either way.
        /// </summary>
        async System.Threading.Tasks.Task TranscribeAudioNoteAsync(string wav, TimeSpan duration)
        {
            var audio = _config.Audio;
            if (!Anaquel.Audio.AudioTools.Locate(Config.Dir, audio.ToolsFolder, audio.WhisperModelFile).ModelExists)
            {
                Status.Text += " Para transcribirla falta el modelo de Whisper (Configuración › Audio).";
                return;
            }
            if (!_transcribing.Add(wav)) return;
            try
            {
                var md = await WriteTranscriptionAsync(wav, wav, duration.TotalSeconds, Path.GetDirectoryName(wav),
                    "Nota de audio — " + File.GetCreationTime(wav).ToString("yyyy-MM-dd HH:mm"), audio.SummarizeNotes, new Progress<string>(m => Status.Text = m));
                if (md == null) { Status.Text = "La nota de audio no tiene palabras que transcribir."; return; }

                CacheMirror.Copy(_config.CacheFolder, md, false);
                DocRelations.Add(md, wav, "transcripción");
                Status.Text = "Nota de audio transcrita en el Inbox: " + Path.GetFileName(md) + ".";
                _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(md, md) }, false);
                _ = _list.RefreshAsync();
            }
            catch (Exception ex)
            {
                App.Log("TranscribeAudioNote", ex);
                Status.Text = "No se pudo transcribir la nota de audio: " + ex.Message;
            }
            finally { _transcribing.Remove(wav); }
        }

        /// <summary>Audios being transcribed now: a note that transcribes itself and a rule that also matches it must not do it twice.</summary>
        readonly HashSet<string> _transcribing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whisper's text of <paramref name="audio"/> as «nombre.md» in <paramref name="folder"/>, with a summary of the AI model before it when
        /// <paramref name="summarize"/> (if the model fails, the text goes alone). <paramref name="wav16"/> is the audio as Whisper reads it, 16 kHz mono WAV: the note
        /// itself, or a converted copy. Returns the new file, or null when nothing was said. The caller relates, caches and indexes it.
        /// </summary>
        async System.Threading.Tasks.Task<string> WriteTranscriptionAsync(string audio, string wav16, double seconds, string folder, string heading, bool summarize, IProgress<string> progress)
        {
            var settings = _config.Audio;
            var tools = Anaquel.Audio.AudioTools.Locate(Config.Dir, settings.ToolsFolder, settings.WhisperModelFile);
            if (!tools.ModelExists) throw new InvalidOperationException("falta el modelo de Whisper (Configuración › Audio)");

            Anaquel.Ai.ILlmClient client = null;
            string model = null;
            if (summarize)
            {
                var problems = new List<string>();
                var created = AiSetup.Create(_config, _secrets, problems, AiTasks.Summary);
                client = created.Client; model = created.Model;
                if (problems.Count > 0) { AppLog.Warn("Transcripción de «" + Path.GetFileName(audio) + "»: sin resumen: " + string.Join("; ", problems)); client = null; }
            }

            var name = Path.GetFileName(audio);
            progress.Report("Transcribiendo «" + name + "»…");
            var started = System.Diagnostics.Stopwatch.StartNew();
            var text = await System.Threading.Tasks.Task.Run(() => Anaquel.Audio.WhisperTranscriber.TranscribeAsync(
                tools.ModelPath, wav16, settings.Language, seconds,
                f => progress.Report("Transcribiendo «" + name + "»: " + (int)(f * 100) + " %"),
                message => AppLog.Info("Transcripción de «" + name + "»: " + message), System.Threading.CancellationToken.None));
            if (string.IsNullOrWhiteSpace(text)) return null;

            string summary = null;
            if (client != null)
            {
                progress.Report("Resumiendo «" + name + "»…");
                try { summary = await Anaquel.Audio.SummaryService.SummarizeAsync(client, model, _config.Ai.Temperature, text, settings.Language, settings.SummaryPrompt, m => AppLog.Info("Transcripción de «" + name + "»: " + m), System.Threading.CancellationToken.None); }
                catch (Exception ex) { AppLog.Warn("Transcripción de «" + name + "»: no se pudo resumir: " + ex.Message); }
            }

            var markdown = new System.Text.StringBuilder();
            markdown.Append("---\n")
                    .Append("audio: \"").Append(name).Append("\"\n")
                    .Append("origen: \"").Append(DocRelations.KeyOf(audio)).Append("\"\n")
                    .Append("fecha: ").Append(File.GetCreationTime(audio).ToString("yyyy-MM-dd HH:mm")).Append('\n')
                    .Append("duracion: ").Append((int)seconds).Append(" s\n")
                    .Append("transcrito con: Whisper (").Append(Path.GetFileName(tools.ModelPath)).Append(")\n---\n\n")
                    .Append("# ").Append(heading).Append("\n\n");
            if (!string.IsNullOrWhiteSpace(summary)) markdown.Append("## Resumen\n\n").Append(summary.Trim()).Append("\n\n## Transcripción\n\n");
            markdown.Append(text.Trim()).Append('\n');

            Directory.CreateDirectory(folder);
            var md = FileOps.UniquePath(Path.Combine(folder, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(audio)) + ".md"), false);
            var staging = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try { File.WriteAllText(staging, markdown.ToString(), new System.Text.UTF8Encoding(false)); File.Move(staging, md); }
            finally { if (File.Exists(staging)) File.Delete(staging); }
            AppLog.Info("Transcrito «" + name + "» → " + md + " (" + started.Elapsed.TotalSeconds.ToString("0") + " s" + (summary != null ? ", con resumen" : "") + ")");
            return md;
        }
    }
}
