using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Indexing;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        sealed class DupFile
        {
            public string BaseName, BaseRoot, Relative, Hash;
            public long Size, Ticks;
            public bool Allowed;
            public string FullPath => Path.Combine(BaseRoot, Relative);
        }

        // ---- dups ----

        /// <summary>
        /// Files with the same content, from the hash the indexes already hold (nothing is read). Only files still on disk count, and the ones
        /// marked as allowed are left out. With --trash, every copy but the kept one goes to the desktop trash.
        /// </summary>
        public static async Task<int> DupsAsync(Env env, Options o, CancellationToken ct)
        {
            var minBytes = o.GetInt("min-kb", 1) * 1024L;
            var rule = (o.Get("keep") ?? "oldest").ToLowerInvariant();
            if (rule != "oldest" && rule != "newest" && rule != "shortest") { Console.Error.WriteLine("--keep admite oldest, newest o shortest."); return 2; }

            var all = new List<DupFile>();
            var gone = 0;
            foreach (var d in Selected(env, o, onlyWithIndex: true))
            {
                var allowed = IntegrityStore.LoadAllowed(d.BaseRoot);
                foreach (var f in IndexInventory.Read(env.DirectoryFor(d)))
                {
                    if (f.Size <= 0 || f.Size < minBytes || string.IsNullOrEmpty(f.Hash)) continue;
                    var file = new DupFile { BaseName = d.Name, BaseRoot = d.BaseRoot, Relative = f.RelativePath, Size = f.Size, Ticks = f.ModifiedTicks, Hash = f.Hash, Allowed = allowed.Contains(f.RelativePath) };
                    if (!File.Exists(file.FullPath)) { gone++; continue; }
                    if (file.Allowed && !o.Has("show-allowed")) continue;
                    all.Add(file);
                }
            }

            // Allowed files are shown only to be listed; they never count as a copy, so a group of one allowed and one plain file is not a group
            var groups = all.Where(f => !f.Allowed).GroupBy(f => f.Size + ":" + f.Hash).Where(g => g.Count() > 1)
                .OrderByDescending(g => g.First().Size * (g.Count() - 1)).ToList();
            if (o.Has("json"))
                return PrintJson(new
                {
                    gone,
                    wasted = groups.Sum(g => g.First().Size * (g.Count() - 1)),
                    groups = groups.Select(g =>
                    {
                        var keeper = Keeper(g, rule);
                        return new
                        {
                            size = g.First().Size,
                            files = g.OrderBy(f => f == keeper ? 0 : 1).ThenBy(f => f.FullPath, StringComparer.Ordinal)
                                .Select(f => new { index = f.BaseName, relative = f.Relative, path = f.FullPath, keep = f == keeper, ticks = f.Ticks }).ToArray(),
                        };
                    }).ToArray(),
                    allowed = all.Where(f => f.Allowed).Select(f => f.FullPath).ToArray(),
                });

            Console.WriteLine(groups.Count + " grupo(s) de duplicados, sobran " + Size(groups.Sum(g => g.First().Size * (g.Count() - 1))) + (gone > 0 ? "  (" + gone + " ficheros del índice ya no están en disco)" : ""));

            var removed = 0; var skipped = 0; long freed = 0;
            foreach (var g in groups.Take(o.Has("trash") ? int.MaxValue : o.GetInt("max", 30)))
            {
                var keep = Keeper(g, rule);
                Console.WriteLine();
                Console.WriteLine(g.Count() + " copias de " + Size(g.First().Size) + " (sobran " + Size(g.First().Size * (g.Count() - 1)) + ")");
                foreach (var f in g.OrderBy(f => f == keep ? 0 : 1).ThenBy(f => f.FullPath, StringComparer.Ordinal))
                {
                    var label = f == keep ? "conservar" : "sobra    ";
                    Console.WriteLine("    " + label + " [" + f.BaseName + "] " + f.Relative + "   " + new DateTime(f.Ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    if (!o.Has("trash") || f == keep) continue;

                    // The index may lag behind the disk: a file that is no longer what was indexed is not touched
                    var info = new FileInfo(f.FullPath);
                    if (!info.Exists || info.Length != f.Size || info.LastWriteTimeUtc.Ticks != f.Ticks) { Console.WriteLine("        omitido: ha cambiado desde que se indexó (actualiza el índice)"); skipped++; continue; }
                    if (!File.Exists(keep.FullPath)) { Console.WriteLine("        omitido: la copia a conservar ya no existe"); skipped++; continue; }
                    var run = await Tools.RunAsync("gio", new[] { "trash", "--", f.FullPath }, TimeSpan.FromSeconds(60), ct);
                    if (run.Ok) { Relations.Moved(env, new[] { new KeyValuePair<string, string>(f.FullPath, f.FullPath) }); removed++; freed += f.Size; Console.WriteLine("        a la papelera"); }
                    else { skipped++; Console.WriteLine("        no se pudo: " + FirstLineOf(run.Error)); }
                }
            }
            var wanted = all.Where(f => f.Allowed).ToList();
            if (wanted.Count > 0)
            {
                Console.WriteLine("\nDuplicados permitidos (" + wanted.Count + "), no cuentan como copia:");
                foreach (var f in wanted.OrderBy(f => f.FullPath, StringComparer.Ordinal)) Console.WriteLine("    [" + f.BaseName + "] " + f.Relative);
            }
            if (!o.Has("trash") && groups.Count > 0) Console.WriteLine("\nNo se ha tocado nada: con --trash [--keep oldest|newest|shortest] las copias que sobran van a la papelera.");
            if (o.Has("trash")) Console.WriteLine("\n" + removed + " a la papelera (" + Size(freed) + "), " + skipped + " omitidos. Ejecuta «index» para que el índice lo sepa.");
            return 0;
        }

        static DupFile Keeper(IEnumerable<DupFile> group, string rule) =>
            rule == "newest" ? group.OrderByDescending(f => f.Ticks).ThenBy(f => f.FullPath, StringComparer.Ordinal).First()
            : rule == "shortest" ? group.OrderBy(f => f.FullPath.Length).ThenBy(f => f.FullPath, StringComparer.Ordinal).First()
            : group.OrderBy(f => f.Ticks).ThenBy(f => f.FullPath, StringComparer.Ordinal).First();

        // ---- dups-allow ----

        /// <summary>Marks files (or, with --remove, unmarks them) as «copies wanted»: dups then ignores them.</summary>
        public static int DupsAllow(Env env, Options o)
        {
            var bases = Selected(env, o, onlyWithIndex: true);
            if (bases.Count != 1) { Console.Error.WriteLine("Indica el índice con --base NOMBRE (uno solo)."); return 2; }
            var baseDefinition = bases[0];
            if (o.Words.Count == 0) { Console.Error.WriteLine("Faltan los ficheros (rutas dentro de la base, relativas o completas)."); return 2; }

            var root = Path.GetFullPath(baseDefinition.BaseRoot).TrimEnd('/') + "/";
            var allowed = IntegrityStore.LoadAllowed(baseDefinition.BaseRoot);
            var changed = 0;
            foreach (var word in o.Words)
            {
                var full = Path.GetFullPath(Path.IsPathRooted(word) ? word : Path.Combine(root, word));
                if (!full.StartsWith(root, StringComparison.Ordinal)) { Console.Error.WriteLine("Fuera de la base «" + baseDefinition.Name + "»: " + word); continue; }
                var relative = full.Substring(root.Length);
                if (o.Has("remove") ? allowed.Remove(relative) : allowed.Add(relative)) { changed++; Console.WriteLine((o.Has("remove") ? "Permiso quitado: " : "Duplicado permitido: ") + relative); }
                else Console.WriteLine("Sin cambios: " + relative);
            }
            if (changed > 0) IntegrityStore.SaveAllowed(baseDefinition.BaseRoot, allowed);
            return 0;
        }
    }
}
