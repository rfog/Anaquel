using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Anaquel
{
    /// <summary>
    /// The application log: one file per day under {data}\logs, each line "time [level] message". Writing never throws (a log that
    /// breaks the program it describes is worse than no log) and files older than 30 days are removed at startup.
    /// Messages must not carry secrets: API keys and the text of documents are never logged.
    /// </summary>
    internal static class AppLog
    {
        const int KeepDays = 30;
        static readonly object Gate = new object();

        public static string Folder => Path.Combine(Config.Dir, "logs");

        public static string FileFor(DateTime day) => Path.Combine(Folder, "anaquel-" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");

        public static string TodayFile => FileFor(DateTime.Now);

        public static void Info(string message) => Write("INF", message);

        public static void Warn(string message, Exception ex = null) => Write("WRN", ex == null ? message : message + " — " + ex.GetType().Name + ": " + ex.Message);

        /// <summary>An error with its full stack, which is what is needed afterwards to understand it.</summary>
        public static void Error(string message, Exception ex = null) => Write("ERR", ex == null ? message : message + "\n" + ex);

        static void Write(string level, string message)
        {
            try
            {
                var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + level + "] " + message.Replace("\r\n", "\n").TrimEnd() + "\n";
                lock (Gate)
                {
                    Directory.CreateDirectory(Folder);
                    File.AppendAllText(TodayFile, line, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        /// <summary>Removes logs older than the retention period. Called once at startup.</summary>
        public static void Prune()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                var cutoff = DateTime.Now.AddDays(-KeepDays);
                foreach (var file in Directory.GetFiles(Folder, "*.log"))
                {
                    try { if (File.GetLastWriteTime(file) < cutoff) File.Delete(file); } catch (IOException) { }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <summary>Log files, newest first.</summary>
        public static List<string> Files()
        {
            if (!Directory.Exists(Folder)) return new List<string>();
            return Directory.GetFiles(Folder, "*.log").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The last <paramref name="maxLines"/> lines of a log file (it may be open for writing, so it is read shared).</summary>
        public static string Tail(string file, int maxLines)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    var queue = new Queue<string>();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        queue.Enqueue(line);
                        if (queue.Count > maxLines) queue.Dequeue();
                    }
                    return string.Join("\n", queue);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return "No se puede leer el registro: " + ex.Message; }
        }
    }
}
