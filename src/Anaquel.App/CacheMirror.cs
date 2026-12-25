using System;
using System.IO;

namespace Anaquel
{
    /// <summary>
    /// Keeps a second copy of everything the app produces in the cache folder (Settings › General). It is a side effect of the
    /// real work, never a reason for it to fail: a missing or unreachable cache only leaves a line in the log.
    /// </summary>
    internal static class CacheMirror
    {
        /// <param name="overwrite">
        /// True replaces a file of the same name (outputs that are themselves overwritten); false keeps what is there and numbers
        /// the copy "(2)", like the PDFs and summaries do.
        /// </param>
        /// <returns>The path of the copy, or null if there was none to make or it failed.</returns>
        public static string Copy(string cacheFolder, string sourcePath, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(cacheFolder) || !File.Exists(sourcePath)) return null;

            try
            {
                var folder = Path.GetFullPath(cacheFolder).TrimEnd('\\', '/');
                var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourcePath)).TrimEnd('\\', '/');
                if (string.Equals(folder, sourceDirectory, StringComparison.OrdinalIgnoreCase)) return null; // already in the cache

                Directory.CreateDirectory(folder);
                var name = Path.GetFileName(sourcePath);
                var target = overwrite ? Path.Combine(folder, name) : FileOps.UniquePath(Path.Combine(folder, name), false);

                // Through a temp name and a rename: the cache is usually a synced folder too
                var staging = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(sourcePath, staging, true);
                    if (overwrite && File.Exists(target)) File.Delete(target);
                    File.Move(staging, target);
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }

                AppLog.Info("Copia en la caché: " + target);
                return target;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                AppLog.Warn("No se pudo copiar a la caché (" + sourcePath + ")", ex);
                return null;
            }
        }
    }
}
