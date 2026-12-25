using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anaquel.Search;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- bases ----

        /// <summary>The «Bases» list of the local config.json. With shared settings the list belongs to the shared file, which is edited from Windows.</summary>
        public static int BasesCommand(Env env, Options o)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "list";
            var args = o.Words.Skip(1).ToList();
            var configured = env.Bases();
            switch (sub)
            {
                case "list":
                    if (configured.Count == 0) Console.WriteLine("No hay bases en la configuración (añade una con: bases add CARPETA).");
                    foreach (var b in configured) Console.WriteLine("  " + b + (Directory.Exists(b) ? "" : "   (no existe)"));
                    return 0;
                case "add":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: bases add CARPETA"); return 2; }
                    var folder = Path.GetFullPath(args[0]).TrimEnd('/');
                    if (!Directory.Exists(folder)) { Console.Error.WriteLine("No existe la carpeta " + folder); return 2; }
                    if (configured.Any(b => SameFolder(b, folder))) { Console.WriteLine("Ya era una base."); return 0; }
                    if (SharedFile() != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida (anaquel-shared.json): añádelas desde la aplicación de Windows."); return 1; }
                    configured.Add(folder);
                    SaveBases(configured);
                    Console.WriteLine("Base añadida: " + folder);
                    return 0;

                    string SharedFile() => RulesStore.SharedFile(env);
                }
                case "remove":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: bases remove CARPETA|NOMBRE [--keep-index] [--json]"); return 2; }
                    var wanted = args[0].TrimEnd('/');
                    bool Matches(string root) => SameFolder(root, wanted) || string.Equals(Path.GetFileName(root.TrimEnd('/')), wanted, StringComparison.OrdinalIgnoreCase);
                    var inConfig = configured.Where(Matches).ToList();
                    // A base can exist only as an index in the store (made with «index --base», or copied from another computer): removing it is deleting that index
                    var known = KnownBases(env).Where(d => d.PortableId != "{Inbox}" && (Matches(d.BaseRoot) || string.Equals(d.Name, wanted, StringComparison.OrdinalIgnoreCase))).ToList();
                    if (inConfig.Count == 0 && known.Count == 0) { Console.Error.WriteLine("No hay ninguna base así (mira: bases list)."); return 2; }
                    if (inConfig.Count > 1 || known.Count > 1) { Console.Error.WriteLine("Hay varias coincidencias: usa la ruta completa."); return 2; }
                    if (inConfig.Count == 1 && RulesStore.SharedFile(env) != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida (anaquel-shared.json): quítalas desde la aplicación de Windows."); return 1; }

                    if (inConfig.Count == 1) { configured.Remove(inConfig[0]); SaveBases(configured); }

                    // As in the Windows app, removing a base deletes its index (an update brings it back) and its saved verification state
                    long freed = 0; var deleted = false; string problem = null;
                    if (!o.Has("keep-index"))
                        foreach (var d in known)
                        {
                            var dir = env.DirectoryFor(d);
                            if (!Directory.Exists(dir)) continue;
                            try
                            {
                                freed = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(x => new FileInfo(x).Length);
                                Directory.Delete(dir, recursive: true);
                                IntegrityStore.Delete(d.BaseRoot);
                                deleted = true;
                            }
                            catch (IOException ex) { problem = "no se pudo borrar el índice (¿se está actualizando?): " + ex.Message; }
                            catch (UnauthorizedAccessException ex) { problem = "no se pudo borrar el índice: " + ex.Message; }
                        }
                    if (o.Has("json")) { PrintJson(new { removedFromConfig = inConfig.Count == 1, indexDeleted = deleted, freedBytes = freed, problem }); return problem == null ? 0 : 1; }
                    Console.WriteLine((inConfig.Count == 1 ? "Base quitada de la lista: " + inConfig[0] : "«" + wanted + "» no estaba en la lista (venía de un índice ya existente)")
                        + (deleted ? ". Índice borrado (" + Size(freed) + "); una actualización lo reconstruye." : o.Has("keep-index") ? ". Se conserva su índice." : "."));
                    Console.WriteLine("No se ha borrado ningún fichero de la base.");
                    if (problem != null) { Console.Error.WriteLine(problem); return 1; }
                    return 0;
                }
                case "move":
                {
                    if (args.Count != 2 || (args[1] != "up" && args[1] != "down")) { Console.Error.WriteLine("Uso: bases move CARPETA|NOMBRE up|down"); return 2; }
                    if (RulesStore.SharedFile(env) != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida: cambia el orden desde Windows."); return 1; }
                    var wantedBase = args[0].TrimEnd('/');
                    var at = configured.FindIndex(r => SameFolder(r, wantedBase) || string.Equals(Path.GetFileName(r.TrimEnd('/')), wantedBase, StringComparison.OrdinalIgnoreCase));
                    if (at < 0) { Console.Error.WriteLine("No hay ninguna base así en la lista (mira: bases list)."); return 2; }
                    var to = args[1] == "up" ? at - 1 : at + 1;
                    if (to < 0 || to >= configured.Count) { Console.WriteLine("Ya está en el extremo."); return 0; }
                    (configured[at], configured[to]) = (configured[to], configured[at]);
                    SaveBases(configured);
                    Console.WriteLine("Orden cambiado.");
                    return 0;
                }
                default: Console.Error.WriteLine("Subórdenes de «bases»: list, add, remove, move."); return 2;
            }

            void SaveBases(List<string> bases)
            {
                var file = Path.Combine(env.DataDir, "config.json");
                var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
                root["Bases"] = JsonNode.Parse(JsonSerializer.Serialize(bases));
                Directory.CreateDirectory(env.DataDir);
                var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(staging, file, overwrite: true);
            }
        }
    }
}
