using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Anaquel.Audio;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    internal sealed partial class SettingsWindow
    {
        string _audioFolder = "";
        string _processedFolder = "";

        void InitAudioTab()
        {
            var a = _config.Audio;
            _audioFolder = a.InputFolder ?? "";
            _processedFolder = a.ProcessedFolder ?? "";
            AudioCleanBox.IsChecked = a.CleanNoise;
            AudioTranscribeBox.IsChecked = a.Transcribe;
            AudioSummarizeBox.IsChecked = a.Summarize;
            AudioCacheCleanBox.IsChecked = a.CacheCleanAudio;
            AudioNoteTranscribeBox.IsChecked = a.TranscribeNotes;
            AudioNoteSummarizeBox.IsChecked = a.SummarizeNotes;
            AudioLangBox.Text = a.Language;
            AudioModelBox.Text = a.WhisperModelFile;
            AudioToolsBox.Text = a.ToolsFolder ?? "";
            AudioPromptBox.Text = string.IsNullOrWhiteSpace(a.SummaryPrompt) ? SummaryService.DefaultPrompt : a.SummaryPrompt;
            ShowAudioFolder();
            ShowToolsStatus();
            ShowProcessedFolder();
            AudioProcessedChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta de audio procesado (biblioteca numerada)", SelectedPath = _processedFolder };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                _processedFolder = dialog.SelectedPath.TrimEnd((char)92, (char)47);
                ShowProcessedFolder();
            };
            AudioProcessedClearButton.Click += (_, __) => { _processedFolder = ""; ShowProcessedFolder(); };

            AudioChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta de la que se toman los audios a procesar", SelectedPath = _audioFolder };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                _audioFolder = dialog.SelectedPath.TrimEnd('\\', '/');
                ShowAudioFolder();
            };
            AudioClearButton.Click += (_, __) => { _audioFolder = ""; ShowAudioFolder(); };
            AudioCheckButton.Click += (_, __) => ShowToolsStatus();
            AudioToolsBox.LostFocus += (_, __) => ShowToolsStatus();
            AudioModelBox.LostFocus += (_, __) => ShowToolsStatus();
            AudioPromptResetButton.Click += (_, __) => AudioPromptBox.Text = SummaryService.DefaultPrompt;
            AudioInstallButton.Click += (_, __) => InstallAudioTools();
        }

        void ShowProcessedFolder() => AudioProcessedBox.Text = _processedFolder.Length == 0 ? "(sin carpeta: no se numera ni se copia)" : _processedFolder;

        void ShowAudioFolder() => AudioFolderBox.Text = _audioFolder.Length == 0 ? "(sin elegir: el audio está desactivado)" : _audioFolder;

        AudioTools CurrentTools() => AudioTools.Locate(Config.Dir, AudioToolsBox.Text.Trim(), string.IsNullOrWhiteSpace(AudioModelBox.Text) ? "ggml-large-v3-turbo.bin" : AudioModelBox.Text.Trim());

        void ShowToolsStatus()
        {
            var tools = CurrentTools();
            string Mark(bool ok) => ok ? "✔" : "✘";
            AudioToolsStatus.Text = Mark(tools.Ffmpeg != null) + " ffmpeg: " + (tools.Ffmpeg ?? "no se encuentra") + "\n" +
                                    Mark(tools.DeepFilter != null) + " deep-filter: " + (tools.DeepFilter ?? "no se encuentra") + "\n" +
                                    Mark(tools.ModelExists) + " modelo de Whisper: " + tools.ModelPath;
        }

        /// <summary>Runs the download script in a visible console, into Anaquel's own tools folder.</summary>
        void InstallAudioTools()
        {
            var script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "Install-AudioTools.ps1");
            if (!File.Exists(script)) { MessageBox.Show(this, "No encuentro tools\\Install-AudioTools.ps1 junto al programa.", "Audio"); return; }

            var folder = string.IsNullOrWhiteSpace(AudioToolsBox.Text) ? AudioTools.DefaultToolsFolder(Config.Dir) : AudioToolsBox.Text.Trim();
            if (MessageBox.Show(this,
                    "Se descargarán ffmpeg (~110 MB), deep-filter (~26 MB) y el modelo de Whisper (hasta 1,5 GB) en:\n" + folder + "\n\nSe omite lo que ya exista. ¿Continuar?",
                    "Descargar herramientas", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;

            try
            {
                Process.Start(new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -ToolsFolder \"" + folder + "\" -WhisperModel large-v3-turbo")
                { UseShellExecute = true });
                AppLog.Info("Descarga de herramientas de audio a " + folder);
            }
            catch (Exception ex) { App.Log("InstallAudioTools", ex); MessageBox.Show(this, ex.Message, "Audio"); }
        }

        void CommitAudio()
        {
            var a = _config.Audio;
            a.InputFolder = _audioFolder;
            a.ProcessedFolder = _processedFolder;
            a.CleanNoise = AudioCleanBox.IsChecked == true;
            a.Transcribe = AudioTranscribeBox.IsChecked == true;
            a.Summarize = AudioSummarizeBox.IsChecked == true;
            a.CacheCleanAudio = AudioCacheCleanBox.IsChecked == true;
            a.TranscribeNotes = AudioNoteTranscribeBox.IsChecked == true;
            a.SummarizeNotes = AudioNoteSummarizeBox.IsChecked == true;
            a.Language = string.IsNullOrWhiteSpace(AudioLangBox.Text) ? "es" : AudioLangBox.Text.Trim();
            a.WhisperModelFile = string.IsNullOrWhiteSpace(AudioModelBox.Text) ? "ggml-large-v3-turbo.bin" : AudioModelBox.Text.Trim();
            a.ToolsFolder = AudioToolsBox.Text.Trim();
            var prompt = AudioPromptBox.Text.Trim();
            a.SummaryPrompt = prompt.Length == 0 || prompt == SummaryService.DefaultPrompt.Trim() ? null : AudioPromptBox.Text;
        }
    }
}
