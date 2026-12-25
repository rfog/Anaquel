using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// Linux replacement for src/Anaquel.Audio/AudioTools.cs (which looks for .exe files and kills with taskkill), with the same public surface,
// so the rest of Anaquel.Audio (pipeline, Whisper, summary, numbering) is linked from Windows unchanged.
namespace Anaquel.Audio
{
    /// <summary>The external pieces the audio pipeline needs: Anaquel's own tools folder (or the one given), then PATH.</summary>
    public sealed class AudioTools
    {
        public string ToolsFolder { get; }
        public string Ffmpeg { get; }
        public string DeepFilter { get; }
        public string ModelPath { get; }

        AudioTools(string folder, string ffmpeg, string deepFilter, string model)
        {
            ToolsFolder = folder; Ffmpeg = ffmpeg; DeepFilter = deepFilter; ModelPath = model;
        }

        public bool ModelExists => File.Exists(ModelPath);

        public static string DefaultToolsFolder(string dataDir) => Path.Combine(dataDir, "tools");

        public static AudioTools Locate(string dataDir, string toolsFolder, string whisperModelFile)
        {
            var folders = new List<string>();
            if (!string.IsNullOrWhiteSpace(toolsFolder)) folders.Add(toolsFolder);
            folders.Add(DefaultToolsFolder(dataDir));

            string Find(string exe) => folders.Select(f => Path.Combine(f, exe)).FirstOrDefault(File.Exists) ?? FindOnPath(exe);

            var model = whisperModelFile ?? "";
            if (!Path.IsPathRooted(model))
                model = folders.Select(f => Path.Combine(f, "models", whisperModelFile)).FirstOrDefault(File.Exists) ?? Path.Combine(folders[0], "models", whisperModelFile);

            return new AudioTools(folders[0], Find("ffmpeg"), Find("deep-filter"), model);
        }

        static string FindOnPath(string fileName) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim('"'), fileName))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Runs a child process, streaming its output line by line; cancelling kills the whole process tree.</summary>
    public static class ProcessRunner
    {
        public static async Task<int> RunAsync(string exe, IEnumerable<string> arguments, Action<string> onLine, CancellationToken ct)
        {
            var info = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true, // ffmpeg would otherwise wait on the terminal
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => Emit(e.Data);
            process.ErrorDataReceived += (_, e) => Emit(e.Data);
            process.Start();
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using (ct.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }))
            {
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                process.WaitForExit(); // flushes the asynchronous output readers
            }
            ct.ThrowIfCancellationRequested();
            return process.ExitCode;

            void Emit(string line) { if (!string.IsNullOrWhiteSpace(line)) onLine?.Invoke(line); }
        }

        /// <summary>Duration in seconds as reported by ffmpeg (it prints it while failing to open a missing output).</summary>
        public static async Task<double> ProbeDurationAsync(string ffmpeg, string input, CancellationToken ct)
        {
            double seconds = 0;
            await RunAsync(ffmpeg, new[] { "-hide_banner", "-i", input }, line =>
            {
                var match = Regex.Match(line, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                if (match.Success)
                    seconds = int.Parse(match.Groups[1].Value) * 3600 + int.Parse(match.Groups[2].Value) * 60
                              + double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            }, ct).ConfigureAwait(false);
            return seconds;
        }
    }
}
