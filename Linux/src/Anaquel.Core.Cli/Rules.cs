using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anaquel.Core.Cli
{
    /// <summary>The «Rules» section of config.json (or of anaquel-shared.json), same shape as the Windows app.</summary>
    internal sealed class RulesSettings
    {
        public string ArchiveFolder { get; set; } = "";
        public string ArchiveSubfolder { get; set; } = "scraps";
        public List<AutoRule> Items { get; set; } = new List<AutoRule>();
    }

    internal static class RulesStore
    {
        static readonly JsonSerializerOptions Read = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        public static RulesSettings Load(Env env)
        {
            var file = SharedFile(env) ?? Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return new RulesSettings();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("Rules", out var rules))
                {
                    var loaded = JsonSerializer.Deserialize<RulesSettings>(rules.GetRawText(), Read) ?? new RulesSettings();
                    loaded.Items = loaded.Items ?? new List<AutoRule>();
                    return loaded;
                }
            }
            catch (JsonException ex) { Console.Error.WriteLine("Reglas: " + ex.Message); }
            return new RulesSettings();
        }

        public static string SharedFile(Env env) =>
            !string.IsNullOrWhiteSpace(env.Machine.SharedFolder) && File.Exists(Path.Combine(env.Machine.SharedFolder, "anaquel-shared.json"))
                ? Path.Combine(env.Machine.SharedFolder, "anaquel-shared.json") : null;

        /// <summary>Writes only the rules list of the local config.json. With shared settings the rules belong to the shared file, edited from Windows.</summary>
        public static bool Save(Env env, List<AutoRule> items)
        {
            if (SharedFile(env) != null) { Console.Error.WriteLine("Las reglas viven en la configuración compartida (anaquel-shared.json): edítalas desde la aplicación de Windows."); return false; }
            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            var rules = root["Rules"] as JsonObject ?? new JsonObject();
            rules["Items"] = JsonNode.Parse(JsonSerializer.Serialize(items));
            root["Rules"] = rules;
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
            return true;
        }

        /// <summary>The usable rules, in order; with autoOnly just the ones marked «al llegar al Inbox».</summary>
        public static List<AutoRule> Enabled(RulesSettings settings, bool autoOnly) =>
            settings.Items.Where(r => r.Enabled && (!autoOnly || r.AutoRun) && RuleEngine.Problem(r) == null).ToList();

        public static string ResolveArchive(Env env, RulesSettings settings) => PathAlias.Resolve(settings.ArchiveFolder ?? "", env.Machine.Roots);
    }

    internal sealed class RuleOp { public string Kind { get; set; } public string From { get; set; } public string To { get; set; } }

    /// <summary>What the rules did (or, in a dry run, would do) to a batch of files.</summary>
    internal sealed class RuleOutcome
    {
        /// <summary>Every operation in the order it happened: undoing them backwards is what puts a rename-then-move chain right.</summary>
        public readonly List<RuleOp> Ops = new List<RuleOp>();
        public readonly List<KeyValuePair<string, string>> Moved = new List<KeyValuePair<string, string>>();
        public readonly List<KeyValuePair<string, string>> Copied = new List<KeyValuePair<string, string>>();
        public readonly List<KeyValuePair<string, string>> Renamed = new List<KeyValuePair<string, string>>();
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Lines = new List<string>();
        public int Skipped;
        public string FirstRule;
        public int Applied => Moved.Count + Copied.Count + Renamed.Count;
    }

    /// <summary>The Windows app's rule runner (MainWindow.Rules.cs) without the window: rules are tried in order, a «final» one ends the file's processing, the others let the next see the file at its new place.</summary>
    internal static class RuleRunner
    {
        public static RuleOutcome Apply(IEnumerable<string> files, List<AutoRule> rules, string archiveFolder, string archiveSubfolder, IDictionary<string, string> roots, Func<string, string> content, bool dryRun)
        {
            var outcome = new RuleOutcome();
            foreach (var original in files)
            {
                if (!File.Exists(original)) { outcome.Skipped++; continue; } // folders are not touched by the rules
                var path = original;
                var applied = false;
                foreach (var rule in rules)
                {
                    try
                    {
                        if (!RuleEngine.Matches(rule, path, content)) continue;
                        applied |= ApplyRule(rule, ref path, roots, outcome, dryRun);
                        outcome.FirstRule = outcome.FirstRule ?? rule.Name;
                        if (rule.StopAfter) break;
                    }
                    catch (Exception ex) { outcome.Errors.Add(Path.GetFileName(path) + " (" + rule.Name + "): " + ex.Message); break; }
                }

                // The old «archive by date» goes last, to what no rule handled
                if (!applied && !string.IsNullOrWhiteSpace(archiveFolder) && Directory.Exists(archiveFolder) && File.Exists(path))
                {
                    try
                    {
                        var created = File.GetCreationTime(path);
                        var destination = Path.Combine(archiveFolder, string.IsNullOrWhiteSpace(archiveSubfolder) ? "scraps" : archiveSubfolder.Trim(), created.Year.ToString("0000"), created.Month.ToString("00"));
                        if (!FileOps.SamePath(Path.GetDirectoryName(path), destination))
                        {
                            var result = dryRun ? FileOps.UniquePath(Path.Combine(destination, Path.GetFileName(path)), false) : Move(path, destination);
                            outcome.Moved.Add(new KeyValuePair<string, string>(path, result));
                            outcome.Ops.Add(new RuleOp { Kind = "Move", From = path, To = result });
                            outcome.Lines.Add("«Archivar por fecha»: " + path + " → " + result);
                            outcome.FirstRule = outcome.FirstRule ?? "Archivar por fecha";
                            applied = true;
                        }
                    }
                    catch (Exception ex) { outcome.Errors.Add(Path.GetFileName(path) + ": " + ex.Message); }
                }
                if (!applied) outcome.Skipped++;
            }
            return outcome;
        }

        /// <summary>Ocr, Summarize, Translate: a new document next to the original (or in the rule's folder); the original stays where it is. Made by this same program, so it is what the buttons do.</summary>
        static bool ApplyDerive(AutoRule rule, string path, IDictionary<string, string> roots, RuleOutcome outcome, bool dryRun)
        {
            var folder = string.IsNullOrWhiteSpace(rule.Destination) ? Path.GetDirectoryName(path) : RuleEngine.ExpandDestination(rule, path, roots);
            if (!Path.IsPathRooted(folder)) throw new InvalidOperationException("la carpeta de destino «" + folder + "» no es una ruta completa (¿falta definir el alias en machine.json?)");
            var stem = Path.GetFileNameWithoutExtension(path);
            if (rule.Action == "Transcribe") return ApplyTranscribe(rule, path, folder, outcome, dryRun);

            var (extension, suffix, arguments) = rule.Action == "Ocr" ? (".pdf", " - OCR", new[] { "ocr", path, "--pdf" })
                : rule.Action == "Translate" ? TranslateRule(path)
                : (".md", " - resumen", new[] { "summarize", path });
            var target = FileOps.UniquePath(Path.Combine(folder, Anaquel.Search.FileNames.Sanitize(stem, 100) + suffix + extension), false);
            outcome.Lines.Add("«" + rule.Name + "» (" + (rule.Action == "Ocr" ? "OCR a PDF" : rule.Action == "Translate" ? "traducir" : "resumir") + "): " + path + " → " + target);
            if (dryRun) { outcome.Copied.Add(new KeyValuePair<string, string>(path, target)); return true; }

            Directory.CreateDirectory(folder);
            var withOut = rule.Action == "Summarize" ? arguments : arguments.Concat(new[] { "--out", target }).ToArray();
            var (code, output, error) = RunSelf(withOut);
            if (code != 0) throw new InvalidOperationException((error.Trim().Length > 0 ? error.Trim().Split('\n').Last() : "falló (código " + code + ")"));
            if (rule.Action == "Summarize") File.WriteAllText(target, output, new UTF8Encoding(false));
            if (!File.Exists(target)) throw new InvalidOperationException("no se creó " + target);
            outcome.Copied.Add(new KeyValuePair<string, string>(path, target)); // counts as a new file (undo sends it to the trash)
            outcome.Ops.Add(new RuleOp { Kind = "Copy", From = path, To = target });
            return true;
        }

        /// <summary>html, text and Markdown are translated in their own format; every other type is printed as a PDF.</summary>
        static (string Extension, string Suffix, string[] Arguments) TranslateRule(string path) =>
            Anaquel.Feeds.DocumentTranslator.KindOf(Path.GetExtension(path)) != Anaquel.Feeds.DocumentKind.None
                ? (Path.GetExtension(path), "_ES", new[] { "translate", path })
                : (".pdf", "_ES", new[] { "translate", path, "--pdf" });

        /// <summary>An audio's words as a .md next to it: the audio command writes its text files in the Inbox, so the new .md is picked from there and moved.</summary>
        static bool ApplyTranscribe(AutoRule rule, string path, string folder, RuleOutcome outcome, bool dryRun)
        {
            var target = FileOps.UniquePath(Path.Combine(folder, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(path), 100) + ".md"), false);
            outcome.Lines.Add("«" + rule.Name + "» (transcribir): " + path + " → " + target);
            if (dryRun) { outcome.Copied.Add(new KeyValuePair<string, string>(path, target)); return true; }

            var inbox = Environment.GetEnvironmentVariable("ANAQUEL_INBOX");
            if (string.IsNullOrEmpty(inbox)) inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".anaquel", "Inbox");
            var before = Directory.Exists(inbox) ? new HashSet<string>(Directory.EnumerateFiles(inbox)) : new HashSet<string>();
            var (code, _, error) = RunSelf(new[] { "audio", path, "--no-clean", "--no-summary" });
            if (code != 0) throw new InvalidOperationException(error.Trim().Length > 0 ? error.Trim().Split('\n').Last() : "falló (código " + code + ")");
            var created = Directory.EnumerateFiles(inbox).Where(f => !before.Contains(f)).ToList();
            var markdown = created.FirstOrDefault(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
            if (markdown == null) throw new InvalidOperationException("no se creó la transcripción");
            Directory.CreateDirectory(folder);
            File.Move(markdown, target);
            foreach (var extra in created.Where(f => !string.Equals(f, markdown, StringComparison.Ordinal) && f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))) { try { File.Delete(extra); } catch (IOException) { } }
            outcome.Copied.Add(new KeyValuePair<string, string>(path, target));
            outcome.Ops.Add(new RuleOp { Kind = "Copy", From = path, To = target });
            return true;
        }

        internal static (int Code, string Output, string Error) RunSelf(string[] arguments)
        {
            var self = Environment.ProcessPath;
            var start = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(self), "dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly().Location);
            foreach (var a in arguments) start.ArgumentList.Add(a);
            start.Environment["ANAQUEL_DATA"] = Anaquel.Config.Dir;
            start.Environment.Remove("ANAQUEL_FALLBACK_PROMPT"); // nobody answers questions here: the default model is used
            using var process = System.Diagnostics.Process.Start(start);
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output, error.Result);
        }

        static string Move(string path, string destination)
        {
            Directory.CreateDirectory(destination);
            return FileOps.Move(path, destination);
        }

        static bool ApplyRule(AutoRule rule, ref string path, IDictionary<string, string> roots, RuleOutcome outcome, bool dryRun)
        {
            if (RuleEngine.IsDerive(rule.Action)) return ApplyDerive(rule, path, roots, outcome, dryRun);
            if (rule.Action == "Rename")
            {
                var name = RuleEngine.ExpandName(rule, path);
                if (string.Equals(name, Path.GetFileName(path), StringComparison.Ordinal)) return false;
                var target = FileOps.UniquePath(Path.Combine(Path.GetDirectoryName(path), name), false);
                if (!dryRun) File.Move(path, target);
                outcome.Lines.Add("«" + rule.Name + "» (renombrar): " + path + " → " + target);
                outcome.Renamed.Add(new KeyValuePair<string, string>(path, target));
                outcome.Ops.Add(new RuleOp { Kind = "Rename", From = path, To = target });
                path = target;
                return true;
            }

            var destination = RuleEngine.ExpandDestination(rule, path, roots);
            if (!Path.IsPathRooted(destination)) throw new InvalidOperationException("la carpeta de destino «" + destination + "» no es una ruta completa (¿falta definir el alias en machine.json?)");
            if (FileOps.SamePath(Path.GetDirectoryName(path), destination)) return false; // already there

            if (rule.Action == "Copy")
            {
                var copy = dryRun ? FileOps.UniquePath(Path.Combine(destination, Path.GetFileName(path)), false) : CopyTo(path, destination);
                outcome.Lines.Add("«" + rule.Name + "» (copiar): " + path + " → " + copy);
                outcome.Copied.Add(new KeyValuePair<string, string>(path, copy));
                outcome.Ops.Add(new RuleOp { Kind = "Copy", From = path, To = copy });
                return true;
            }

            var moved = dryRun ? FileOps.UniquePath(Path.Combine(destination, Path.GetFileName(path)), false) : Move(path, destination);
            outcome.Lines.Add("«" + rule.Name + "» (mover): " + path + " → " + moved);
            outcome.Moved.Add(new KeyValuePair<string, string>(path, moved));
            outcome.Ops.Add(new RuleOp { Kind = "Move", From = path, To = moved });
            path = moved;
            return true;
        }

        static string CopyTo(string path, string destination)
        {
            Directory.CreateDirectory(destination);
            return FileOps.Copy(path, destination);
        }

        // ---- undo: the last batch is kept in a file, so «rules undo» works from another run ----

        static string UndoFile(Env env) => Path.Combine(env.DataDir, "rules-last.json");

        public static void RememberForUndo(Env env, RuleOutcome outcome)
        {
            if (outcome.Applied == 0) return;
            var items = outcome.Ops;
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(UndoFile(env), JsonSerializer.Serialize(items), new UTF8Encoding(false));
        }

        /// <summary>Puts the last batch back: moves and renames return to where they were, copies go to the trash. Returns the lines to show, or null when there is nothing to undo.</summary>
        public static List<string> Undo(Env env, Func<string, bool> trash)
        {
            var file = UndoFile(env);
            if (!File.Exists(file)) return null;
            var lines = new List<string>();
            var items = JsonSerializer.Deserialize<List<RuleOp>>(File.ReadAllText(file)) ?? new List<RuleOp>();
            foreach (var item in Enumerable.Reverse(items))
            {
                try
                {
                    if (!File.Exists(item.To)) { lines.Add("ya no está: " + item.To); continue; }
                    if (item.Kind == "Copy") { lines.Add(trash(item.To) ? "copia a la papelera: " + item.To : "no se pudo mandar a la papelera: " + item.To); continue; }
                    var back = FileOps.UniquePath(item.From, false);
                    Directory.CreateDirectory(Path.GetDirectoryName(back));
                    File.Move(item.To, back);
                    lines.Add(item.To + " → " + back);
                }
                catch (Exception ex) { lines.Add("error con " + item.To + ": " + ex.Message); }
            }
            File.Delete(file);
            return lines;
        }
    }
}
