using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// Relocating the folder that holds the indexes. An index is a self-contained folder ("Name-hash": Lucene files plus a sidecar,
    /// no absolute paths inside), so moving it needs no re-indexing: it is found again by the same name wherever the store is.
    /// </summary>
    internal static class IndexStorage
    {
        const string SidecarName = "anaquel-index.json";

        /// <summary>Index folders directly inside <paramref name="storage"/>.</summary>
        public static List<string> IndexFolders(string storage)
        {
            if (!Directory.Exists(storage)) return new List<string>();
            return Directory.GetDirectories(storage).Where(d => File.Exists(Path.Combine(d, SidecarName)) || File.Exists(Path.Combine(d, "devonwin-index.json"))).ToList();
        }

        public static long SizeOf(IEnumerable<string> folders)
        {
            long total = 0;
            foreach (var folder in folders)
            {
                try { foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) total += f.Length; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return total;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024 * 1024) return Math.Max(1, bytes / 1024) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.#") + " MB";
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB";
        }

        /// <summary>Free space of the drive that holds <paramref name="folder"/> (it need not exist yet), or null if unknown.</summary>
        public static long? FreeSpace(string folder)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(folder));
                return string.IsNullOrEmpty(root) ? (long?)null : new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return null; }
        }

        /// <summary>Null when the folder can hold the indexes, otherwise why not.</summary>
        public static string Validate(string newFolder, string oldFolder, IEnumerable<string> sourceRoots)
        {
            if (!Path.IsPathRooted(newFolder)) return "Elige una ruta completa.";
            if (FileOps.IsSameOrInside(newFolder, oldFolder) && !FileOps.SamePath(newFolder, oldFolder))
                return "La carpeta nueva no puede estar dentro de la actual.";
            foreach (var root in sourceRoots)
                if (FileOps.IsSameOrInside(newFolder, root)) return "No guardes los índices dentro de una base: se indexarían a sí mismos.";

            try
            {
                Directory.CreateDirectory(newFolder);
                var probe = Path.Combine(newFolder, "~escritura-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "x");
                File.Delete(probe);
            }
            catch (Exception ex) { return "No se puede escribir en esa carpeta: " + ex.Message; }
            return null;
        }

        /// <summary>True for folders that a sync client watches: Lucene files change constantly and would be uploaded and conflict.</summary>
        public static bool LooksSynchronized(string folder)
        {
            var upper = (folder ?? "").ToUpperInvariant();
            return new[] { "ONEDRIVE", "DROPBOX", "SYNOLOGYDRIVE", "GOOGLE DRIVE", "GOOGLEDRIVE", "ICLOUD", "\\BOX\\", "NEXTCLOUD" }.Any(upper.Contains);
        }

        /// <summary>
        /// Moves every index folder from <paramref name="from"/> to <paramref name="to"/>. Same drive: a rename, instant. Another drive:
        /// copy, then delete the original only once the copy is complete, so a failure never loses an index.
        /// </summary>
        public static Task<int> MoveAsync(string from, string to, IProgress<string> progress, CancellationToken ct) =>
            Task.Run(() =>
            {
                var moved = 0;
                Directory.CreateDirectory(to);
                var sameDrive = string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase);

                foreach (var source in IndexFolders(from))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(source);
                    var target = Path.Combine(to, name);
                    if (Directory.Exists(target)) { progress?.Report(name + ": ya existe en el destino, se deja como está"); continue; }

                    progress?.Report("Moviendo " + name + "…");
                    if (sameDrive)
                    {
                        Directory.Move(source, target);
                    }
                    else
                    {
                        try { CopyTree(source, target, ct); }
                        catch
                        {
                            try { if (Directory.Exists(target)) Directory.Delete(target, true); } catch { } // never leave half an index behind
                            throw;
                        }
                        Directory.Delete(source, true);
                    }
                    moved++;
                }
                return moved;
            }, ct);

        static void CopyTree(string source, string target, CancellationToken ct)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                ct.ThrowIfCancellationRequested();
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
            foreach (var dir in Directory.GetDirectories(source)) CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)), ct);
        }
    }
}
