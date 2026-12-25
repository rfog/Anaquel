using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel.Core.Cli
{
    internal sealed class ToolResult
    {
        public int ExitCode { get; set; }
        public string Output { get; set; } = "";
        public string Error { get; set; } = "";
        public bool Ok => ExitCode == 0;
    }

    /// <summary>The Linux programs the core leans on (tesseract, pdftoppm, gio, wl-paste…): found on PATH, run without a shell so paths need no quoting.</summary>
    internal static class Tools
    {
        public static bool Exists(string name) => Find(name) != null;

        public static string Find(string name)
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
                if (OperatingSystem.IsWindows() && File.Exists(candidate + ".exe")) return candidate + ".exe"; // only so the core can be exercised on Windows
            }
            return null;
        }

        /// <summary>Runs a program and waits for it; a program that is missing or overruns the timeout is a failed result, never an exception.</summary>
        public static async Task<ToolResult> RunAsync(string program, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct, IDictionary<string, string> env = null, string stdin = null)
        {
            var info = new ProcessStartInfo(program)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) info.ArgumentList.Add(a);
            if (env != null) foreach (var pair in env) info.Environment[pair.Key] = pair.Value;

            Process process;
            try { process = Process.Start(info); }
            catch (Exception ex) { return new ToolResult { ExitCode = 127, Error = program + ": " + ex.Message }; }

            using (process)
            {
                if (stdin != null) await process.StandardInput.WriteAsync(stdin);
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(timeout);
                try { await process.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException)
                {
                    try { process.Kill(true); } catch { }
                    if (ct.IsCancellationRequested) throw;
                    return new ToolResult { ExitCode = 124, Error = program + ": tiempo agotado (" + (int)timeout.TotalSeconds + " s)" };
                }
                return new ToolResult { ExitCode = process.ExitCode, Output = await output, Error = (await error).Trim() };
            }
        }
    }
}
