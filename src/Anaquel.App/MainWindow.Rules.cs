using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>
    /// A rule decides where a file goes. The runner asks the rules in order and the first one with an answer wins, so more rules
    /// (by extension, by name…) can be added to <see cref="BuildRules"/> without touching the runner.
    /// </summary>
    internal interface IMoveRule
    {
        string Name { get; }

        /// <summary>The folder the file must be moved to, or null when this rule does not apply to it.</summary>
        string DestinationFor(string file);
    }

    /// <summary>Files go to {folder}\{subfolder}\yyyy\MM by creation date, like the PDF archive of DeskPanel.</summary>
    internal sealed class ArchiveByDateRule : IMoveRule
    {
        readonly string _folder;
        readonly string _subfolder;

        public ArchiveByDateRule(string folder, string subfolder) { _folder = folder; _subfolder = subfolder; }

        public string Name => "Archivar por fecha";

        public string DestinationFor(string file)
        {
            var created = File.GetCreationTime(file); // a sync client or a copy that changes it files the document under that month
            return Path.Combine(_folder, _subfolder, created.Year.ToString("0000"), created.Month.ToString("00"));
        }
    }

    public partial class MainWindow
    {
        /// <summary>The rules configured in Configuración › Reglas, in the order they are tried.</summary>
        List<IMoveRule> BuildRules()
        {
            var rules = new List<IMoveRule>();
            var r = _config.Rules;
            if (!string.IsNullOrWhiteSpace(r.ArchiveFolder) && Directory.Exists(r.ArchiveFolder))
                rules.Add(new ArchiveByDateRule(r.ArchiveFolder, string.IsNullOrWhiteSpace(r.ArchiveSubfolder) ? "scraps" : r.ArchiveSubfolder.Trim()));
            return rules;
        }

        /// <summary>What the rules did to a batch of files.</summary>
        sealed class RuleOutcome
        {
            public readonly List<KeyValuePair<string, string>> Moved = new List<KeyValuePair<string, string>>();
            public readonly List<KeyValuePair<string, string>> Copied = new List<KeyValuePair<string, string>>();
            public readonly List<KeyValuePair<string, string>> Renamed = new List<KeyValuePair<string, string>>();
            public readonly List<string> Errors = new List<string>();
            public readonly List<string> Folders = new List<string>();
            public int Skipped;
            public string FirstRule;
            public readonly List<DeriveJob> Derive = new List<DeriveJob>();
            public int Applied => Moved.Count + Copied.Count + Renamed.Count + Derive.Count;
        }

        /// <summary>
        /// Right click on «Ejecutar reglas»: the rules listed, to run just one on the selection (the left click still runs all the active ones).
        /// </summary>
        void ShowRulesMenu()
        {
            var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = RulesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var all = new System.Windows.Controls.MenuItem { Header = "Todas las reglas activas" };
            all.Click += async (_, __) => await RunRulesAsync();
            menu.Items.Add(all);
            menu.Items.Add(new System.Windows.Controls.Separator());

            foreach (var rule in _config.Rules.Items)
            {
                var captured = rule;
                var item = new System.Windows.Controls.MenuItem { Header = (string.IsNullOrWhiteSpace(rule.Name) ? "(sin nombre)" : rule.Name) + (rule.Enabled ? "" : "  (desactivada)") };
                var problem = RuleEngine.Problem(rule);
                if (problem != null) { item.IsEnabled = false; item.ToolTip = problem; }
                else item.Click += async (_, __) => await RunRulesAsync(captured);
                menu.Items.Add(item);
            }

            if (BuildRules().Count > 0)
            {
                var archive = new System.Windows.Controls.MenuItem { Header = "Archivar por fecha" };
                archive.Click += async (_, __) => await RunRulesAsync(null, true);
                menu.Items.Add(archive);
            }
            if (menu.Items.Count == 2)
                menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "No hay reglas: créalas en Configuración › Reglas", IsEnabled = false });
            menu.IsOpen = true;
        }

        List<AutoRule> EnabledRules(bool autoOnly) => _config.Rules.Items.Where(r => r.Enabled && (!autoOnly || r.AutoRun) && RuleEngine.Problem(r) == null).ToList();

        /// <summary>The text of a file for the "content contains" condition: from the index when it is current, otherwise extracted now.</summary>
        string RuleContent(string path)
        {
            try { return _index.TryGetIndexedContent(path) ?? ReadDocumentText(path); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Runs the rules on each file, in order. A rule that applies and is "stop" ends the processing of that file; otherwise the next rules
        /// see it where it is now. Works on any thread; the caller refreshes the screen and the indexes.
        /// </summary>
        RuleOutcome ApplyRules(IEnumerable<string> files, List<AutoRule> rules, IMoveRule legacy)
        {
            var outcome = new RuleOutcome();
            var roots = MachineSettings.Current.Roots;
            foreach (var original in files)
            {
                if (!File.Exists(original)) { outcome.Skipped++; continue; } // folders are not touched by the rules
                var path = original;
                var applied = false;
                var jobsFrom = outcome.Derive.Count; // the jobs of this file start here
                foreach (var rule in rules)
                {
                    try
                    {
                        if (!RuleEngine.Matches(rule, path, RuleContent)) continue;
                        applied |= ApplyRule(rule, ref path, roots, outcome);
                        // A document-making action queued earlier in this chain must find the file where a later rule left it
                        for (var j = jobsFrom; j < outcome.Derive.Count; j++) outcome.Derive[j].Path = path;
                        outcome.FirstRule = outcome.FirstRule ?? rule.Name;
                        if (rule.StopAfter) break;
                    }
                    catch (Exception ex)
                    {
                        outcome.Errors.Add(Path.GetFileName(path) + " (" + rule.Name + "): " + ex.Message);
                        App.Log("Rule " + rule.Name + " " + path, ex);
                        break;
                    }
                }

                if (!applied && legacy != null && File.Exists(path))
                {
                    try
                    {
                        var destination = legacy.DestinationFor(path);
                        if (destination != null && !FileOps.SamePath(Path.GetDirectoryName(path), destination))
                        {
                            Directory.CreateDirectory(destination);
                            var result = FileOps.Move(path, destination);
                            outcome.Moved.Add(new KeyValuePair<string, string>(path, result));
                            outcome.Folders.Add(destination);
                            outcome.FirstRule = outcome.FirstRule ?? legacy.Name;
                            App.Info("Regla «" + legacy.Name + "»: " + path + " → " + result);
                            applied = true;
                        }
                    }
                    catch (Exception ex) { outcome.Errors.Add(Path.GetFileName(path) + ": " + ex.Message); App.Log("Rule " + path, ex); }
                }
                if (!applied) outcome.Skipped++;
            }
            return outcome;
        }

        /// <summary>Applies one rule that matched; <paramref name="path"/> becomes the file's new path when it moved or was renamed.</summary>
        static bool ApplyRule(AutoRule rule, ref string path, IDictionary<string, string> roots, RuleOutcome outcome)
        {
            if (rule.Action == "Rename")
            {
                var name = RuleEngine.ExpandName(rule, path);
                if (string.Equals(name, Path.GetFileName(path), StringComparison.Ordinal)) return false;
                var folder = Path.GetDirectoryName(path);
                var target = FileOps.UniquePath(Path.Combine(folder, name), false);
                File.Move(path, target);
                App.Info("Regla «" + rule.Name + "»: " + path + " → " + target);
                outcome.Renamed.Add(new KeyValuePair<string, string>(path, target));
                path = target;
                return true;
            }

            if (RuleEngine.IsDerive(rule.Action))
            {
                // The original stays; the new document goes to the folder of the rule, or next to it. It is made later, one at a time (see RunDerivedJobsAsync).
                var folder = string.IsNullOrWhiteSpace(rule.Destination) ? null : RuleEngine.ExpandDestination(rule, path, roots);
                if (folder != null && !Path.IsPathRooted(folder)) throw new InvalidOperationException("la carpeta «" + folder + "» no es una ruta completa (¿falta definir el alias en este equipo?)");
                outcome.Derive.Add(new DeriveJob { Rule = rule.Name, Action = rule.Action, Origin = path, Path = path, Folder = folder });
                return true;
            }

            var destination = RuleEngine.ExpandDestination(rule, path, roots);
            if (!Path.IsPathRooted(destination)) throw new InvalidOperationException("la carpeta de destino «" + destination + "» no es una ruta completa (¿falta definir el alias en este equipo?)");
            if (FileOps.SamePath(Path.GetDirectoryName(path), destination)) return false; // already there

            Directory.CreateDirectory(destination);
            outcome.Folders.Add(destination);
            outcome.Folders.Add(Path.GetDirectoryName(path));
            if (rule.Action == "Copy")
            {
                var copy = FileOps.Copy(path, destination);
                App.Info("Regla «" + rule.Name + "» (copiar): " + path + " → " + copy);
                outcome.Copied.Add(new KeyValuePair<string, string>(path, copy));
                return true;
            }

            var moved = FileOps.Move(path, destination);
            App.Info("Regla «" + rule.Name + "»: " + path + " → " + moved);
            outcome.Moved.Add(new KeyValuePair<string, string>(path, moved));
            path = moved;
            return true;
        }

        /// <summary>Updates the screen, the undo list and the indexes after rules changed files.</summary>
        void FinishRules(RuleOutcome outcome, string label)
        {
            RefreshTreeFolders(outcome.Folders.Concat(new[] { _config.Rules.ArchiveFolder }).ToArray());
            RefreshResultsAvailability();
            if (outcome.Moved.Count > 0)
            {
                PushUndo(new UndoEntry { Copy = false, DestinationLabel = label, Items = outcome.Moved.ToList() });
                _ = IndexAfterTransferAsync(outcome.Moved.ToList(), true);
            }
            if (outcome.Copied.Count > 0)
            {
                PushUndo(new UndoEntry { Copy = true, DestinationLabel = label, Items = outcome.Copied.ToList() });
                _ = IndexAfterTransferAsync(outcome.Copied.ToList(), false);
            }
            if (outcome.Renamed.Count > 0) _ = IndexAfterTransferAsync(outcome.Renamed.ToList(), true); // a rename is not undoable with «Deshacer»
            if (outcome.Derive.Count > 0) { var derived = RunDerivedJobsAsync(outcome.Derive.ToList()); }
        }

        /// <summary>Runs the active rules on the selection; with <paramref name="only"/>, just that rule (even if it is switched off), or just the archive-by-date one.</summary>
        async Task RunRulesAsync(AutoRule only = null, bool archiveOnly = false)
        {
            var single = only != null || archiveOnly;
            var rules = only != null ? new List<AutoRule> { only } : archiveOnly ? new List<AutoRule>() : EnabledRules(false);
            var legacy = only != null ? null : BuildRules().FirstOrDefault();
            var problems = single ? new List<string>() : _config.Rules.Items.Where(r => r.Enabled).Select(RuleEngine.Problem).Where(p => p != null).ToList();
            if (only != null && RuleEngine.Problem(only) != null) { Status.Text = RuleEngine.Problem(only); return; }
            if (rules.Count == 0 && legacy == null)
            {
                Status.Text = problems.Count > 0 ? problems[0] : "No hay ninguna regla activa: créalas en Configuración › Reglas.";
                OpenSettings("rules");
                return;
            }

            var selected = SelectedPaths();
            if (selected.Count == 0) { Status.Text = "Selecciona primero los ficheros a los que aplicar las reglas."; return; }

            Status.Text = "Aplicando las reglas a " + selected.Count + " elemento(s)…";
            var outcome = await Task.Run(() => ApplyRules(selected, rules, legacy));

            var message = outcome.Applied + " cambio(s) hechos" + (outcome.Skipped > 0 ? ", " + outcome.Skipped + " sin regla que aplicar" : "");
            if (outcome.Errors.Count > 0) message += " — " + outcome.Errors.Count + " con error: " + outcome.Errors[0];
            if (problems.Count > 0) message += " — regla ignorada: " + problems[0];
            Status.Text = message;
            App.Info("Reglas: " + message);
            FinishRules(outcome, outcome.FirstRule ?? "reglas");
        }
    }
}