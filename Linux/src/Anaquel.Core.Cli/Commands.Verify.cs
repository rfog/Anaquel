using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- verify ----

        /// <summary>
        /// Compares every base with the state saved the last time its changes were accepted (new, bigger or smaller, other date, deleted),
        /// by name, size and date only. The first time a base is verified its state is just saved. Nothing in the base is touched.
        /// </summary>
        public static async Task<int> VerifyAsync(Env env, Options o, CancellationToken ct)
        {
            var bases = new List<IndexDefinition>();
            foreach (var path in o.GetAll("base")) bases.Add(env.DefinitionFor(Path.GetFullPath(path)));
            if (o.Has("known")) bases = KnownBases(env).Where(d => d.PortableId != "{Inbox}").ToList();
            else if (o.Has("all") || bases.Count == 0) bases = env.Bases().Select(env.DefinitionFor).ToList();
            var jsonBases = new List<object>();
            if (bases.Count == 0) { Console.Error.WriteLine("No hay bases: usa --base RUTA o define Bases en config.json / en la configuración compartida."); return 2; }

            var max = o.GetInt("max", 200);
            var total = 0;
            foreach (var b in bases)
            {
                if (!Directory.Exists(b.BaseRoot)) { Console.Error.WriteLine("Se salta «" + b.Name + "»: no existe " + b.BaseRoot); continue; }
                var last = DateTime.MinValue;
                var progress = new SyncProgress<string>(message =>
                {
                    if (Console.IsErrorRedirected || DateTime.UtcNow - last < TimeSpan.FromMilliseconds(700)) return;
                    last = DateTime.UtcNow;
                    Console.Error.Write("\r" + (b.Name + ": " + message).PadRight(100).Substring(0, 100));
                });

                var timer = System.Diagnostics.Stopwatch.StartNew();
                var result = await Task.Run(() => FileVerifier.Verify(b.Name, b.BaseRoot, progress, ct), ct);
                if (!Console.IsErrorRedirected) Console.Error.Write("\r".PadRight(102) + "\r");

                if (o.Has("json"))
                {
                    jsonBases.Add(new
                    {
                        name = b.Name, root = b.BaseRoot, files = result.Files, baseline = result.BaselineCreated, accepted = o.Has("accept") && result.Changes.Count > 0,
                        changes = result.Changes.Select(c => new { kind = c.KindText, relative = c.Relative, detail = c.Detail }).ToArray(),
                    });
                    if (o.Has("accept")) FileVerifier.Accept(b.BaseRoot, result.Changes);
                    continue;
                }

                Console.WriteLine(b.Name + "  (" + result.Files + " ficheros, " + timer.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s)");
                if (result.BaselineCreated) { Console.WriteLine("  Primera verificación: se ha guardado el estado inicial. A partir de ahora se listarán los cambios."); continue; }
                if (result.Changes.Count == 0) { Console.WriteLine("  Sin cambios."); continue; }

                foreach (var change in result.Changes.Take(max))
                    Console.WriteLine("  " + change.KindText.PadRight(16) + " " + change.Relative + "   " + change.Detail);
                if (result.Changes.Count > max) Console.WriteLine("  … y " + (result.Changes.Count - max) + " más (--max N)");
                total += result.Changes.Count;

                if (o.Has("accept")) { FileVerifier.Accept(b.BaseRoot, result.Changes); Console.WriteLine("  Aceptados " + result.Changes.Count + " cambio(s): dejarán de salir."); }
            }

            if (o.Has("json")) return PrintJson(new { bases = jsonBases.ToArray() });
            if (total > 0 && !o.Has("accept")) Console.WriteLine("\n" + total + " cambio(s). Con --accept pasan al estado guardado y dejan de salir.");
            return 0;
        }
    }
}
