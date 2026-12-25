using System;
using System.IO;

namespace Anaquel
{
    /// <summary>Moving and copying files and folders, shared by the inbox watcher and the move/copy dialog.</summary>
    internal static class FileOps
    {
        public static bool SamePath(string a, string b) =>
            string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or lives below it (a sibling like "Docs2" is not inside "Docs").</summary>
        public static bool IsSameOrInside(string path, string root)
        {
            if (path == null || root == null) return false;
            var r = root.TrimEnd('\\', '/');
            var p = path.TrimEnd('\\', '/');
            return p.Equals(r, StringComparison.OrdinalIgnoreCase) ||
                   p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        public static string UniquePath(string path, bool isDir)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            var dir = Path.GetDirectoryName(path);
            var name = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            var ext = isDir ? "" : Path.GetExtension(path);
            for (var n = 2; ; n++)
            {
                var candidate = Path.Combine(dir, name + " (" + n + ")" + ext);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }

        /// <summary>Moves a file or folder into <paramref name="targetFolder"/> (never overwriting: a repeated name gets "(2)"). Returns the final path.</summary>
        public static string Move(string source, string targetFolder)
        {
            var isDir = Directory.Exists(source);
            if (SamePath(Path.GetDirectoryName(source.TrimEnd('\\', '/')) ?? "", targetFolder)) return source; // already there
            if (isDir && IsSameOrInside(targetFolder, source))
                throw new InvalidOperationException("No se puede mover una carpeta dentro de sí misma.");

            var target = UniquePath(Path.Combine(targetFolder, Path.GetFileName(source.TrimEnd('\\', '/'))), isDir);
            if (!isDir)
            {
                File.Move(source, target); // across volumes this copies then deletes
            }
            else if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(source, target);
            }
            else
            {
                CopyDirectory(source, target);
                Directory.Delete(source, true);
            }
            return target;
        }

        public static string Copy(string source, string targetFolder)
        {
            var isDir = Directory.Exists(source);
            if (isDir && IsSameOrInside(targetFolder, source))
                throw new InvalidOperationException("No se puede copiar una carpeta dentro de sí misma.");

            var target = UniquePath(Path.Combine(targetFolder, Path.GetFileName(source.TrimEnd('\\', '/'))), isDir);
            if (isDir) CopyDirectory(source, target);
            else File.Copy(source, target);
            return target;
        }

        static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var f in Directory.EnumerateFiles(source)) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
            foreach (var d in Directory.EnumerateDirectories(source)) CopyDirectory(d, Path.Combine(target, Path.GetFileName(d)));
        }
    }
}
