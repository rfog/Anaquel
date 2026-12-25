using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Anaquel
{
    /// <summary>
    /// One automatic rule: when every filled-in condition holds for a file, the action is applied to it. Rules run in list order, and a rule
    /// that is not "stop" lets the next ones see the file at its new place or name, so they can be chained (rename, then file by year).
    /// </summary>
    internal sealed class AutoRule
    {
        public string Name { get; set; } = "Nueva regla";
        public bool Enabled { get; set; } = true;

        /// <summary>Also apply it by itself to files that arrive in the Inbox (off by default: the manual «Ejecutar reglas» button always applies it).</summary>
        public bool AutoRun { get; set; }

        // Conditions. Empty = not checked. Lists are separated by commas or semicolons and match when ANY of their items does.
        public string Extensions { get; set; } = "";
        public string NameContains { get; set; } = "";
        public string NameRegex { get; set; } = "";
        public string ContentContains { get; set; } = "";
        public long MinSizeKb { get; set; }
        public long MaxSizeKb { get; set; }
        public int OlderThanDays { get; set; }

        /// <summary>
        /// Move, Copy, Rename, or one that makes a new document from the file and leaves it where it is: Ocr (searchable PDF), Summarize (.md), Translate (same format in
        /// Spanish) or Transcribe (an audio's words as .md, with Whisper).
        /// </summary>
        public string Action { get; set; } = "Move";

        /// <summary>Target folder for Move and Copy. May use {Alias}/… and the tokens of <see cref="RuleEngine.ExpandPattern"/>.</summary>
        public string Destination { get; set; } = "";

        /// <summary>New name (without extension) for Rename; same tokens.</summary>
        public string RenamePattern { get; set; } = "";

        /// <summary>When it applies, later rules are not tried for that file.</summary>
        public bool StopAfter { get; set; } = true;

        public override string ToString() => Name;

        public bool NeedsContent => !string.IsNullOrWhiteSpace(ContentContains);
    }

    internal static class RuleEngine
    {
        public static readonly string[] Actions = { "Move", "Copy", "Rename", "Ocr", "Summarize", "Translate", "Transcribe" };

        /// <summary>The actions that create a derived document (slow: they run after the rules, one at a time) instead of changing the file.</summary>
        public static bool IsDerive(string action) => action == "Ocr" || action == "Summarize" || action == "Translate" || action == "Transcribe";

        public static string ActionLabel(string action) =>
            action == "Copy" ? "Copiar a" : action == "Rename" ? "Renombrar" : action == "Ocr" ? "OCR a PDF" : action == "Summarize" ? "Resumir" : action == "Translate" ? "Traducir (mismo formato)"
            : action == "Transcribe" ? "Transcribir" : "Mover a";

        static IEnumerable<string> Items(string list) =>
            (list ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0);

        /// <summary>Whether the file satisfies every condition that is filled in. <paramref name="content"/> is asked for only when needed, and last.</summary>
        public static bool Matches(AutoRule rule, string path, Func<string, string> content)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return false;

            var extensions = Items(rule.Extensions).Select(e => e.TrimStart('.').ToLowerInvariant()).ToList();
            if (extensions.Count > 0 && !extensions.Contains(info.Extension.TrimStart('.').ToLowerInvariant())) return false;

            if (rule.MinSizeKb > 0 && info.Length < rule.MinSizeKb * 1024) return false;
            if (rule.MaxSizeKb > 0 && info.Length > rule.MaxSizeKb * 1024) return false;
            if (rule.OlderThanDays > 0 && info.CreationTime > DateTime.Now.AddDays(-rule.OlderThanDays)) return false;

            var name = AskService.Fold(info.Name);
            var nameTerms = Items(rule.NameContains).Select(AskService.Fold).ToList();
            if (nameTerms.Count > 0 && !nameTerms.Any(name.Contains)) return false;

            if (!string.IsNullOrWhiteSpace(rule.NameRegex))
            {
                try { if (!Regex.IsMatch(info.Name, rule.NameRegex, RegexOptions.IgnoreCase)) return false; }
                catch (ArgumentException) { return false; } // an invalid pattern never matches
            }

            if (rule.NeedsContent)
            {
                var text = content?.Invoke(path);
                if (string.IsNullOrEmpty(text)) return false;
                var folded = AskService.Fold(text);
                if (!Items(rule.ContentContains).Select(AskService.Fold).Any(folded.Contains)) return false;
            }
            return true;
        }

        /// <summary>
        /// Replaces {yyyy} {yy} {MM} {dd} (creation date of the file), {name} (without extension), {ext} (without the dot) and {parent}
        /// (name of the folder it is in). Unknown braces are left as they are.
        /// </summary>
        public static string ExpandPattern(string pattern, string file)
        {
            var created = File.GetCreationTime(file);
            return Regex.Replace(pattern ?? "", @"\{(yyyy|yy|MM|dd|name|ext|parent)\}", m =>
            {
                switch (m.Groups[1].Value)
                {
                    case "yyyy": return created.Year.ToString("0000");
                    case "yy": return (created.Year % 100).ToString("00");
                    case "MM": return created.Month.ToString("00");
                    case "dd": return created.Day.ToString("00");
                    case "name": return Path.GetFileNameWithoutExtension(file);
                    case "ext": return Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                    default: return new DirectoryInfo(Path.GetDirectoryName(file) ?? "").Name;
                }
            });
        }

        /// <summary>The folder a Move or Copy goes to, with the alias of this computer and the date tokens resolved.</summary>
        public static string ExpandDestination(AutoRule rule, string file, IDictionary<string, string> roots) =>
            ExpandPattern(SharedConfig.Resolve(rule.Destination, roots), file);

        /// <summary>The file name Rename gives (keeps the extension), cleaned for the file system.</summary>
        public static string ExpandName(AutoRule rule, string file)
        {
            var name = Anaquel.Search.FileNames.Sanitize(ExpandPattern(rule.RenamePattern, file).Trim());
            return name.Length == 0 ? Path.GetFileName(file) : name + Path.GetExtension(file);
        }

        /// <summary>Why a rule cannot be used yet, or null.</summary>
        public static string Problem(AutoRule rule)
        {
            if (string.IsNullOrWhiteSpace(rule.Name)) return "La regla no tiene nombre.";
            if (rule.Action == "Rename" && string.IsNullOrWhiteSpace(rule.RenamePattern)) return "«" + rule.Name + "»: falta el nombre nuevo.";
            if (rule.Action != "Rename" && !IsDerive(rule.Action) && string.IsNullOrWhiteSpace(rule.Destination)) return "«" + rule.Name + "»: falta la carpeta de destino.";
            if (!string.IsNullOrWhiteSpace(rule.NameRegex))
            {
                try { new Regex(rule.NameRegex); }
                catch (ArgumentException) { return "«" + rule.Name + "»: la expresión regular del nombre no es válida."; }
            }
            return null;
        }
    }
}
