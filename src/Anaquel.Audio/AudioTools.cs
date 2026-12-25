using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Anaquel.Audio;

/// <summary>
/// The external pieces the audio pipeline needs. Anaquel uses its own tools folder if it has them, then DeskPanel's
/// (already installed on this machine), then whatever is on PATH.
/// </summary>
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

    static string DeskPanelToolsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskPanel", "tools");

    public static AudioTools Locate(string dataDir, string toolsFolder, string whisperModelFile)
    {
        var folders = new List<string>();
        if (!string.IsNullOrWhiteSpace(toolsFolder)) folders.Add(toolsFolder);
        folders.Add(DefaultToolsFolder(dataDir));
        folders.Add(DeskPanelToolsFolder);

        string Find(string exe) => folders.Select(f => Path.Combine(f, exe)).FirstOrDefault(File.Exists) ?? FindOnPath(exe);

        var model = whisperModelFile ?? "";
        if (!Path.IsPathRooted(model))
            model = folders.Select(f => Path.Combine(f, "models", whisperModelFile)).FirstOrDefault(File.Exists) ?? Path.Combine(folders[0], "models", whisperModelFile);

        return new AudioTools(folders[0], Find("ffmpeg.exe"), Find("deep-filter.exe"), model);
    }

    static string FindOnPath(string fileName) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator)
        .Where(d => d.Trim().Length > 0)
        .Select(d => { try { return Path.Combine(d.Trim('"'), fileName); } catch (ArgumentException) { return null; } })
        .FirstOrDefault(p => p != null && File.Exists(p));
}

/// <summary>Runs a child process, streaming its output line by line; cancelling kills the whole process tree.</summary>
public static class ProcessRunner
{
    public static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return argument;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') sb.Append('\\', backslashes * 2 + 1).Append('"');
            else sb.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }

    public static async Task<int> RunAsync(string exe, IEnumerable<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe, string.Join(" ", arguments.Select(Quote)))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using (var process = new Process { StartInfo = info, EnableRaisingEvents = true })
        {
            var exited = new TaskCompletionSource<int>();
            process.OutputDataReceived += (_, e) => Emit(e.Data);
            process.ErrorDataReceived += (_, e) => Emit(e.Data);
            process.Exited += (_, __) => exited.TrySetResult(0);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using (ct.Register(() => KillTree(process)))
            {
                await exited.Task.ConfigureAwait(false);
                process.WaitForExit(); // flushes the asynchronous output readers
            }
            ct.ThrowIfCancellationRequested();
            return process.ExitCode;
        }

        void Emit(string line)
        {
            if (!string.IsNullOrWhiteSpace(line)) onLine?.Invoke(line);
        }
    }

    static void KillTree(Process process)
    {
        try
        {
            // .NET Framework has no Kill(entireProcessTree)
            using (var killer = Process.Start(new ProcessStartInfo("taskkill", "/PID " + process.Id + " /T /F") { CreateNoWindow = true, UseShellExecute = false }))
                killer?.WaitForExit(5000);
        }
        catch (Exception) { try { process.Kill(); } catch (InvalidOperationException) { } }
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
