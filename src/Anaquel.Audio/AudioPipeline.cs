using System.Globalization;
using System.Text;
using Anaquel.Ai;

namespace Anaquel.Audio;

public sealed class AudioProgress
{
    public string Step { get; set; }
    public int StepNumber { get; set; }
    public int StepCount { get; set; }
    public double? Fraction { get; set; }
}

public sealed class AudioJobOptions
{
    public string InputPath { get; set; }
    public string TempRoot { get; set; }
    public AudioTools Tools { get; set; }
    public bool CleanNoise { get; set; }
    public bool Transcribe { get; set; }
    public bool Summarize { get; set; }

    /// <summary>All results go here (Anaquel: the Inbox). A name already taken there gets "(2)" so nothing is overwritten.</summary>
    public string OutputFolder { get; set; }
    public string Language { get; set; }
    public ILlmClient Llm { get; set; }
    public string LlmModel { get; set; }
    public double Temperature { get; set; }
    public string SummaryPrompt { get; set; }

    /// <summary>Called with each file written, so the caller can copy it to the cache.</summary>
    public Action<string> OutputWritten { get; set; }
}

public sealed class AudioJobResult
{
    public IReadOnlyList<string> Outputs { get; set; }
}

/// <summary>
/// One audio file through the enabled stages: DeepFilterNet noise removal + mastering (exported as m4a), whisper.cpp
/// transcription, and an LLM summary. Each result is written as soon as its stage ends. Anything that fails throws, so the
/// caller keeps the input audio.
/// </summary>
public static class AudioPipeline
{
    // Same chain DeskPanel applies after DeepFilterNet
    const string MasteringFilter =
        "highpass=f=80,lowpass=f=15000,acompressor=threshold=-18dB:ratio=3:attack=5:release=50,loudnorm=I=-16:TP=-1.5:LRA=11";

    public static async Task<AudioJobResult> RunAsync(
        AudioJobOptions job, IProgress<AudioProgress> progress, Action<string> log, CancellationToken ct)
    {
        var needTranscript = job.Transcribe || job.Summarize;
        var stepCount = (job.CleanNoise ? 1 : 0) + (needTranscript ? 1 : 0) + (job.Summarize ? 1 : 0);
        if (stepCount == 0) throw new InvalidOperationException("No hay ningún paso activado en la configuración de audio.");
        // Before cleaning: failing after it would leave the clean m4a in the Inbox, and a retry would add a «(2)» copy
        if (needTranscript) CppRuntime.EnsureUsable(log);

        var baseName = ChooseBaseName(job);
        var outputs = new List<string>();
        var step = 0;
        void Report(string name, double? fraction) =>
            progress?.Report(new AudioProgress { Step = name, StepNumber = step, StepCount = stepCount, Fraction = fraction });
        void Written(string path) { outputs.Add(path); job.OutputWritten?.Invoke(path); }

        var work = Path.Combine(job.TempRoot, "audio-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(work);
        try
        {
            var ffmpeg = job.Tools.Ffmpeg ?? throw new FileNotFoundException("No se encuentra ffmpeg.");
            var duration = await ProcessRunner.ProbeDurationAsync(ffmpeg, job.InputPath, ct).ConfigureAwait(false);
            log("Duración: " + TimeSpan.FromSeconds(duration).ToString(@"hh\:mm\:ss"));

            var audioForAsr = job.InputPath;
            Directory.CreateDirectory(job.OutputFolder);

            if (job.CleanNoise)
            {
                step++;
                Report("Limpiando ruido", null);
                var cleaned = await DenoiseAsync(job, ffmpeg, work, duration, f => Report("Limpiando ruido", f), log, ct).ConfigureAwait(false);

                var target = Path.Combine(job.OutputFolder, baseName + ".m4a");
                MoveInto(cleaned, target);
                log("Audio limpio: " + target);
                Written(target);
                audioForAsr = target;
            }

            string transcript = null;
            if (needTranscript)
            {
                step++;
                Report("Transcribiendo", 0);
                transcript = await TranscribeAsync(job, ffmpeg, audioForAsr, work, duration, f => Report("Transcribiendo", f), log, ct).ConfigureAwait(false);

                if (job.Transcribe)
                {
                    var target = Path.Combine(job.OutputFolder, baseName + ".txt");
                    WriteText(target, transcript);
                    log("Transcripción: " + target + " (" + transcript.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length + " palabras)");
                    Written(target);
                }
            }

            if (job.Summarize)
            {
                step++;
                Report("Generando resumen", null);
                var llm = job.Llm ?? throw new InvalidOperationException("No hay proveedor de IA configurado.");
                var model = job.LlmModel ?? throw new InvalidOperationException("No hay modelo de IA elegido.");
                log("Resumen con " + llm.DisplayName + " / " + model);

                var summary = await SummaryService.SummarizeAsync(llm, model, job.Temperature, transcript, job.Language, job.SummaryPrompt, log, ct).ConfigureAwait(false);
                var target = Path.Combine(job.OutputFolder, baseName + ".md");
                WriteText(target, SummaryService.BuildDocument(summary, baseName, llm.DisplayName, LlmModels.Used(llm, model)));
                log("Resumen: " + target);
                Written(target);
            }

            progress?.Report(new AudioProgress { Step = "Terminado", StepNumber = stepCount, StepCount = stepCount, Fraction = 1 });
            return new AudioJobResult { Outputs = outputs };
        }
        finally
        {
            TryDeleteDirectory(work);
        }
    }

    /// <summary>The audio's name, or "name (2)" and so on, so that none of the three results collides with a file already there.</summary>
    static string ChooseBaseName(AudioJobOptions job)
    {
        var name = Path.GetFileNameWithoutExtension(job.InputPath);
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? name : name + " (" + n + ")";
            if (new[] { ".m4a", ".txt", ".md" }.All(ext => !File.Exists(Path.Combine(job.OutputFolder, candidate + ext)))) return candidate;
        }
    }

    // Through the destination's own folder and a rename, so a sync client never sees a half-written file
    static void MoveInto(string source, string target)
    {
        var staging = Path.Combine(Path.GetDirectoryName(target), "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, staging, true);
            File.Move(staging, target);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    static void WriteText(string target, string text)
    {
        var staging = Path.Combine(Path.GetDirectoryName(target), "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(staging, text, new UTF8Encoding(false));
            File.Move(staging, target);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    static async Task<string> DenoiseAsync(
        AudioJobOptions job, string ffmpeg, string work, double duration, Action<double> onFraction, Action<string> log, CancellationToken ct)
    {
        var deepFilter = job.Tools.DeepFilter
                         ?? throw new FileNotFoundException("No se encuentra deep-filter. Ejecuta Install-AudioTools.ps1.");

        // DeepFilterNet works at 48 kHz mono; converting first also makes any input format acceptable
        var wav48 = Path.Combine(work, "in48.wav");
        log("Convirtiendo a WAV 48 kHz mono…");
        await RunFfmpegAsync(ffmpeg, new[] { "-y", "-i", job.InputPath, "-vn", "-ar", "48000", "-ac", "1", "-c:a", "pcm_s16le", wav48 },
            duration, f => onFraction(f * 0.2), log, ct).ConfigureAwait(false);

        var outDir = Path.Combine(work, "df");
        Directory.CreateDirectory(outDir);
        log("Quitando ruido con DeepFilterNet3…");
        onFraction(0.2);
        var captured = new List<string>();
        var exit = await ProcessRunner.RunAsync(deepFilter, new[] { wav48, "-o", outDir }, line =>
        {
            captured.Add(line);
            log("  " + line);
        }, ct).ConfigureAwait(false);

        var denoised = Path.Combine(outDir, "in48.wav");
        if (exit != 0 || !File.Exists(denoised))
            throw new InvalidOperationException("deep-filter falló (código " + exit + "). " + string.Join(" | ", captured.Skip(Math.Max(0, captured.Count - 3))));

        onFraction(0.7);
        var m4a = Path.Combine(work, "final.m4a");
        log("Masterizando y exportando a m4a…");
        await RunFfmpegAsync(ffmpeg,
            new[] { "-y", "-i", denoised, "-af", MasteringFilter, "-ar", "48000", "-c:a", "aac", "-b:a", "128k", m4a },
            duration, f => onFraction(0.7 + f * 0.3), log, ct).ConfigureAwait(false);
        return m4a;
    }

    static async Task<string> TranscribeAsync(
        AudioJobOptions job, string ffmpeg, string audio, string work, double duration, Action<double> onFraction,
        Action<string> log, CancellationToken ct)
    {
        if (!job.Tools.ModelExists) throw new FileNotFoundException("No se encuentra el modelo de Whisper: " + job.Tools.ModelPath);

        var wav16 = Path.Combine(work, "asr16.wav");
        log("Preparando audio 16 kHz para Whisper…");
        await RunFfmpegAsync(ffmpeg, new[] { "-y", "-i", audio, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 },
            duration, null, log, ct).ConfigureAwait(false);

        log("Transcribiendo con " + Path.GetFileName(job.Tools.ModelPath) + " (idioma " + job.Language + ")…");
        return await WhisperTranscriber.TranscribeAsync(job.Tools.ModelPath, wav16, job.Language, duration, onFraction, log, ct).ConfigureAwait(false);
    }

    /// <summary>Runs ffmpeg with <c>-progress</c> so long conversions can report a fraction.</summary>
    static async Task RunFfmpegAsync(
        string ffmpeg, IEnumerable<string> arguments, double duration, Action<double> onFraction, Action<string> log, CancellationToken ct)
    {
        var tail = new Queue<string>();
        var args = new List<string> { "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1" };
        args.AddRange(arguments);

        var exit = await ProcessRunner.RunAsync(ffmpeg, args, line =>
        {
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && duration > 0
                && long.TryParse(line.Substring("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros))
            {
                onFraction?.Invoke(Math.Max(0, Math.Min(1, micros / 1000000.0 / duration)));
            }
            else if (!line.Contains("=") || line.StartsWith("error", StringComparison.OrdinalIgnoreCase))
            {
                // With -progress, status lines are key=value; anything else is a real message
                tail.Enqueue(line);
                if (tail.Count > 5) tail.Dequeue();
            }
        }, ct).ConfigureAwait(false);

        if (exit != 0) throw new InvalidOperationException("ffmpeg falló (código " + exit + "). " + string.Join(" | ", tail));
    }

    static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, true); }
        catch (IOException) { } // left for a later sweep
        catch (UnauthorizedAccessException) { }
    }
}
