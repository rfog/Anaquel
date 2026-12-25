using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Extraction;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>The text of a file for the «content contains» condition: from the index when it is current, otherwise extracted now.</summary>
        static Func<string, string> RuleContentReader(Env env)
        {
            var index = new IndexService(env, Selected(env, new Options(), onlyWithIndex: true));
            return path =>
            {
                try { return index.TryGetIndexedContent(path) ?? (index.Extractors.TryGet(Path.GetExtension(path), out var extractor) ? extractor.ExtractFile(path) : null); }
                catch (Exception) { return null; }
            };
        }

        static async Task<bool> TrashQuietlyAsync(string path, CancellationToken ct) =>
            Tools.Exists("gio") && (await Tools.RunAsync("gio", new[] { "trash", "--", path }, TimeSpan.FromSeconds(60), ct)).Ok;

        // ---- rules ----

        public static async Task<int> RulesAsync(Env env, Options o, CancellationToken ct)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "list";
            var args = o.Words.Skip(1).ToList();
            switch (sub)
            {
                case "list": return RulesList(env, o);
                case "add": return RulesAdd(env, o, args);
                case "remove": return RulesChange(env, args, (items, rule) => items.Remove(rule), "quitada");
                case "enable": return RulesChange(env, args, (items, rule) => { rule.Enabled = true; return true; }, "activada");
                case "disable": return RulesChange(env, args, (items, rule) => { rule.Enabled = false; return true; }, "desactivada");
                case "run": return RulesRun(env, o, args);
                case "undo": return await RulesUndoAsync(env, ct);
                default: Console.Error.WriteLine("Subórdenes de «rules»: list, add, remove, enable, disable, run, undo."); return 2;
            }
        }

        static string Describe(AutoRule r)
        {
            var conditions = new List<string>();
            if (r.Extensions.Length > 0) conditions.Add("tipos: " + r.Extensions);
            if (r.NameContains.Length > 0) conditions.Add("nombre contiene: " + r.NameContains);
            if (r.NameRegex.Length > 0) conditions.Add("nombre ~ " + r.NameRegex);
            if (r.ContentContains.Length > 0) conditions.Add("texto contiene: " + r.ContentContains);
            if (r.MinSizeKb > 0) conditions.Add("≥ " + r.MinSizeKb + " KB");
            if (r.MaxSizeKb > 0) conditions.Add("≤ " + r.MaxSizeKb + " KB");
            if (r.OlderThanDays > 0) conditions.Add("creado hace más de " + r.OlderThanDays + " días");
            var action = r.Action == "Rename" ? "renombrar a «" + r.RenamePattern + "»" : RuleEngine.IsDerive(r.Action) ? RuleEngine.ActionLabel(r.Action).ToLowerInvariant() + (r.Destination.Length > 0 ? " en " + r.Destination : " junto al original") : (r.Action == "Copy" ? "copiar a " : "mover a ") + r.Destination;
            return (conditions.Count == 0 ? "cualquier fichero" : string.Join(" y ", conditions)) + " → " + action;
        }

        static int RulesList(Env env, Options o)
        {
            var settings = RulesStore.Load(env);
            if (o.Has("json"))
                return PrintJson(new { rules = settings.Items.Select(r => new { name = r.Name, enabled = r.Enabled, auto = r.AutoRun, stop = r.StopAfter, action = r.Action, description = Describe(r), problem = RuleEngine.Problem(r) }).ToArray(), readOnly = RulesStore.SharedFile(env) != null });
            if (settings.Items.Count == 0 && string.IsNullOrWhiteSpace(settings.ArchiveFolder)) { Console.WriteLine("No hay reglas. Crea una con: rules add NOMBRE --ext pdf --dest \"{Nube}/Facturas/{yyyy}\""); return 0; }
            var n = 0;
            foreach (var r in settings.Items)
            {
                var problem = RuleEngine.Problem(r);
                Console.WriteLine((++n).ToString().PadLeft(2) + ". " + (r.Enabled ? "[x]" : "[ ]") + " " + r.Name + (r.AutoRun ? "   (al llegar al Inbox)" : "") + (r.StopAfter ? "" : "   (encadenable)"));
                Console.WriteLine("        " + Describe(r));
                if (problem != null) Console.WriteLine("        ! " + problem);
            }
            if (!string.IsNullOrWhiteSpace(settings.ArchiveFolder)) Console.WriteLine("\nAl final, lo que nada manejó se archiva por fecha en " + RulesStore.ResolveArchive(env, settings) + "/" + settings.ArchiveSubfolder + "/aaaa/MM");
            if (RulesStore.SharedFile(env) != null) Console.WriteLine("\n(reglas de la configuración compartida: solo lectura aquí)");
            return 0;
        }

        static int RulesAdd(Env env, Options o, List<string> args)
        {
            if (args.Count != 1) { Console.Error.WriteLine("Uso: rules add NOMBRE [--ext pdf,epub] [--name-contains a,b] [--regex RE] [--content a,b] [--min-kb N] [--max-kb N] [--older-days N]\n                  --action Move|Copy|Rename --dest CARPETA | --rename PATRÓN [--auto] [--no-stop] [--disabled]"); return 2; }
            var action = (o.Get("action") ?? (o.Has("rename") ? "Rename" : "Move"));
            action = RuleEngine.Actions.FirstOrDefault(a => string.Equals(a, action, StringComparison.OrdinalIgnoreCase));
            if (action == null) { Console.Error.WriteLine("--action admite Move, Copy o Rename."); return 2; }

            var rule = new AutoRule
            {
                Name = args[0], Enabled = !o.Has("disabled"), AutoRun = o.Has("auto"), StopAfter = !o.Has("no-stop"), Action = action,
                Extensions = o.Get("ext") ?? "", NameContains = o.Get("name-contains") ?? "", NameRegex = o.Get("regex") ?? "", ContentContains = o.Get("content") ?? "",
                MinSizeKb = o.GetInt("min-kb", 0), MaxSizeKb = o.GetInt("max-kb", 0), OlderThanDays = o.GetInt("older-days", 0),
                Destination = o.Get("dest") ?? "", RenamePattern = o.Get("rename") ?? "",
            };
            var problem = RuleEngine.Problem(rule);
            if (problem != null) { Console.Error.WriteLine(problem); return 2; }

            var items = RulesStore.Load(env).Items;
            if (items.Any(r => string.Equals(r.Name, rule.Name, StringComparison.OrdinalIgnoreCase))) { Console.Error.WriteLine("Ya hay una regla llamada «" + rule.Name + "»."); return 2; }
            items.Add(rule);
            if (!RulesStore.Save(env, items)) return 1;
            Console.WriteLine("Regla añadida: " + rule.Name + "\n    " + Describe(rule));
            if (rule.AutoRun) Console.WriteLine("Se aplicará sola a lo que llegue al Inbox mientras «monitor» esté en marcha.");
            return 0;
        }

        static int RulesChange(Env env, List<string> args, Func<List<AutoRule>, AutoRule, bool> change, string verb)
        {
            if (args.Count != 1) { Console.Error.WriteLine("Falta el nombre de la regla."); return 2; }
            var items = RulesStore.Load(env).Items;
            var rule = items.FirstOrDefault(r => string.Equals(r.Name, args[0], StringComparison.OrdinalIgnoreCase));
            if (rule == null) { Console.Error.WriteLine("No hay ninguna regla llamada «" + args[0] + "» (mira: rules list)."); return 2; }
            change(items, rule);
            if (!RulesStore.Save(env, items)) return 1;
            Console.WriteLine("Regla " + verb + ": " + rule.Name);
            return 0;
        }

        static int RulesRun(Env env, Options o, List<string> args)
        {
            var settings = RulesStore.Load(env);
            var rules = RulesStore.Enabled(settings, autoOnly: false);
            var archive = RulesStore.ResolveArchive(env, settings);
            // --only NAME: just that rule (even if it is switched off), and not the old «archive by date»
            if (o.Has("only"))
            {
                rules = settings.Items.Where(r => string.Equals(r.Name, o.Get("only"), StringComparison.OrdinalIgnoreCase)).ToList();
                if (rules.Count == 0) { Console.Error.WriteLine("No hay ninguna regla llamada «" + o.Get("only") + "»."); return 2; }
                archive = "";
            }
            foreach (var r in settings.Items.Where(r => r.Enabled)) { var p = RuleEngine.Problem(r); if (p != null) Console.Error.WriteLine("Regla ignorada: " + p); }
            if (rules.Count == 0 && string.IsNullOrWhiteSpace(archive)) { Console.Error.WriteLine("No hay ninguna regla activa (mira: rules list)."); return 2; }

            var files = args.Select(Path.GetFullPath).ToList();
            if (o.Has("inbox") && Directory.Exists(env.InboxPath)) files.AddRange(Directory.EnumerateFiles(env.InboxPath));
            if (files.Count == 0) { Console.Error.WriteLine("Indica los ficheros (o --inbox para los del Inbox)."); return 2; }

            var dry = o.Has("dry-run");
            var outcome = RuleRunner.Apply(files, rules, archive, settings.ArchiveSubfolder, env.Machine.Roots, RuleContentReader(env), dry);
            foreach (var line in outcome.Lines) Console.WriteLine((dry ? "haría " : "") + line);
            foreach (var error in outcome.Errors) Console.Error.WriteLine("Error: " + error);
            Console.WriteLine("\n" + outcome.Applied + (dry ? " cambio(s) previstos" : " cambio(s) hechos") + (outcome.Skipped > 0 ? ", " + outcome.Skipped + " sin regla que aplicar" : "") + (outcome.Errors.Count > 0 ? ", " + outcome.Errors.Count + " con error" : "") + ".");
            if (dry) { Console.WriteLine("No se ha tocado nada. (Las reglas encadenables posteriores se evalúan al ejecutar de verdad.)"); return 0; }
            Relations.Moved(env, outcome.Moved.Concat(outcome.Renamed));
            RuleRunner.RememberForUndo(env, outcome);
            if (outcome.Applied > 0) Console.WriteLine("«rules undo» lo deshace. Ejecuta «index» para que los índices lo sepan.");
            return outcome.Errors.Count == 0 ? 0 : 1;
        }

        static async Task<int> RulesUndoAsync(Env env, CancellationToken ct)
        {
            var paths = new List<string>();
            var lines = RuleRunner.Undo(env, path => { paths.Add(path); return true; });
            if (lines == null) { Console.WriteLine("No hay nada que deshacer."); return 0; }

            // Copies made by a rule go to the trash after the undo log is cleared (the callback above only collected them)
            foreach (var line in lines) Console.WriteLine(line);
            foreach (var path in paths) if (!await TrashQuietlyAsync(path, ct)) Console.Error.WriteLine("No se pudo mandar a la papelera: " + path);
            Console.WriteLine("Hecho. Ejecuta «index» para que los índices lo sepan.");
            return 0;
        }
    }
}
