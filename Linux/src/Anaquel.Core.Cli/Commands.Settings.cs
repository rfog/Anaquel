using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anaquel.Feeds;
using Anaquel.Search.Extraction;

namespace Anaquel.Core.Cli
{
    // The settings of this computer that live in machine.json (aliases, shared folder, web interface, Inbox, extraction limits): one place for the shell's Settings window
    internal static partial class Commands
    {
        static readonly string[] LimitNames = { "textMb", "xmlPartMb", "epubChapterMb", "zipEntryMb", "zipTotalMb", "zipCharsM", "highlightCharsM", "previewCharsM" };

        static JsonObject LoadMachineNode(Env env)
        {
            var file = Path.Combine(env.DataDir, "machine.json");
            try { if (File.Exists(file)) return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
            catch (JsonException) { }
            return new JsonObject();
        }

        static void SaveMachineNode(Env env, JsonObject node)
        {
            var file = Path.Combine(env.DataDir, "machine.json");
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        /// <summary>Applies the extraction limits chosen in the settings; called once at start so every command (index, search, preview) uses them.</summary>
        public static void ApplyLimits(Env env)
        {
            var limits = env.Machine.Limits;
            if (limits != null)
            {
                long Pick(string name, long fallback) => limits.TryGetValue(name, out var v) ? v : fallback;
                ExtractionLimits.TextMb = Pick("textMb", ExtractionLimits.TextMb);
                ExtractionLimits.XmlPartMb = Pick("xmlPartMb", ExtractionLimits.XmlPartMb);
                ExtractionLimits.EpubChapterMb = Pick("epubChapterMb", ExtractionLimits.EpubChapterMb);
                ExtractionLimits.ZipEntryMb = Pick("zipEntryMb", ExtractionLimits.ZipEntryMb);
                ExtractionLimits.ZipTotalMb = Pick("zipTotalMb", ExtractionLimits.ZipTotalMb);
                ExtractionLimits.ZipCharsM = Pick("zipCharsM", ExtractionLimits.ZipCharsM);
                ExtractionLimits.HighlightCharsM = Pick("highlightCharsM", ExtractionLimits.HighlightCharsM);
                ExtractionLimits.PreviewCharsM = Pick("previewCharsM", ExtractionLimits.PreviewCharsM);
            }
            if (env.Machine.ExtraTextExtensions is { Count: > 0 })
                ExtractionLimits.ExtraTextExtensions = env.Machine.ExtraTextExtensions.Select(e => e.StartsWith(".") ? e : "." + e).ToList();
        }

        public static int SettingsCommand(Env env, Options o)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "show";
            switch (sub)
            {
                case "show": return SettingsShow(env, o);
                case "set": return SettingsSet(env, o);
                default: Console.Error.WriteLine("Uso: settings show [--json] | set CLAVE VALOR [--move-content]"); return 2;
            }
        }

        static int SettingsShow(Env env, Options o)
        {
            var m = env.Machine;
            var web = m.Web ?? new WebSettings();
            var limits = new Dictionary<string, long>
            {
                ["textMb"] = ExtractionLimits.TextMb, ["xmlPartMb"] = ExtractionLimits.XmlPartMb, ["epubChapterMb"] = ExtractionLimits.EpubChapterMb, ["zipEntryMb"] = ExtractionLimits.ZipEntryMb,
                ["zipTotalMb"] = ExtractionLimits.ZipTotalMb, ["zipCharsM"] = ExtractionLimits.ZipCharsM, ["highlightCharsM"] = ExtractionLimits.HighlightCharsM, ["previewCharsM"] = ExtractionLimits.PreviewCharsM,
            };
            var data = new
            {
                inbox = env.InboxPath,
                inboxCustom = !string.IsNullOrWhiteSpace(m.Inbox),
                sharedFolder = m.SharedFolder,
                aliases = m.Roots.ToDictionary(p => p.Key, p => p.Value),
                namesFirst = m.NamesFirst,
                web = new { enabled = web.Enabled, lan = web.Lan, port = web.Port, downloads = web.AllowDownloads, uploads = web.AllowUploads, inbox = web.AllowInbox, maxUploadMB = web.MaxUploadMB, hasToken = File.Exists(WebBackend.TokenFile(env)), published = web.PublishedIndexes ?? new List<string>(), hasPassword = File.Exists(PasswordFile(env)) },
                limits,
                extraTextExtensions = m.ExtraTextExtensions ?? new List<string>(),
                extras = OcrAndFeedsForShow(env),
                markdown = new { css = MarkdownCssOf(env) ?? "", defaultCss = MarkdownView.DefaultCss },
                indexes = KnownBases(env).Select(d => d.Name).Concat(new[] { "Inbox" }).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            };
            if (o.Has("json")) return PrintJson(data);
            Console.WriteLine(JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        static int SettingsSet(Env env, Options o)
        {
            if (o.Words.Count < 2) { Console.Error.WriteLine("Uso: settings set CLAVE [VALOR]   (claves: inbox, shared, names-first, alias.NOMBRE, web.enabled|lan|port|downloads|publish, limit.<nombre>, text-extensions)"); return 2; }
            var key = o.Words[1].ToLowerInvariant();
            var value = string.Join(" ", o.Words.Skip(2)).Trim();
            if (TrySetOcrOrFeeds(env, key, value, out var handled)) return handled;
            var node = LoadMachineNode(env);
            bool Flag() => value.Equals("on", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" || value.Equals("sí", StringComparison.OrdinalIgnoreCase);

            if (key == "inbox")
            {
                var target = value.Length == 0 ? "" : Path.GetFullPath(value);
                var current = env.InboxPath;
                var destination = target.Length == 0 ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".anaquel", "Inbox") : target;
                if (!string.Equals(Path.GetFullPath(current).TrimEnd('/'), destination.TrimEnd('/'), StringComparison.Ordinal))
                {
                    var a = Path.GetFullPath(current).TrimEnd('/') + "/"; var b = destination.TrimEnd('/') + "/";
                    if (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)) { Console.Error.WriteLine("La nueva carpeta no puede estar dentro de la actual ni al revés."); return 2; }
                    if (env.Bases().Any(base1 => { var r = Path.GetFullPath(base1).TrimEnd('/') + "/"; return b.StartsWith(r, StringComparison.Ordinal) || r.StartsWith(b, StringComparison.Ordinal); }))
                    { Console.Error.WriteLine("El Inbox no puede estar dentro de una base (ni contener una)."); return 2; }
                    Directory.CreateDirectory(destination);
                    if (o.Has("move-content") && Directory.Exists(current))
                    {
                        var moved = 0;
                        foreach (var entry in Directory.EnumerateFileSystemEntries(current))
                        {
                            var name = Path.GetFileName(entry);
                            var to = UniquePath(destination, Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
                            if (Directory.Exists(entry)) Directory.Move(entry, to); else File.Move(entry, to);
                            moved++;
                        }
                        Console.WriteLine(moved + " elemento(s) movidos al nuevo Inbox.");
                    }
                }
                if (target.Length == 0) node.Remove("Inbox"); else node["Inbox"] = target;
                Console.WriteLine("Inbox: " + destination);
            }
            else if (key == "shared") { if (value.Length == 0) node.Remove("SharedFolder"); else node["SharedFolder"] = Path.GetFullPath(value); }
            else if (key == "names-first") node["NamesFirst"] = Flag();
            else if (key.StartsWith("alias."))
            {
                var name = o.Words[1].Substring(6).Trim();
                if (name.Length == 0 || name.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-')) { Console.Error.WriteLine("Nombre de alias no válido (letras, cifras, _ y -)."); return 2; }
                var roots = node["Roots"] as JsonObject ?? new JsonObject();
                foreach (var existing in roots.Select(p => p.Key).Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList()) roots.Remove(existing);
                if (value.Length > 0) roots[name] = Path.GetFullPath(value);
                node["Roots"] = roots;
            }
            else if (key.StartsWith("web."))
            {
                var web = node["Web"] as JsonObject ?? new JsonObject();
                switch (key.Substring(4))
                {
                    case "enabled": web["Enabled"] = Flag(); break;
                    case "lan": web["Lan"] = Flag(); break;
                    case "downloads": web["AllowDownloads"] = Flag(); break;
                    case "uploads": web["AllowUploads"] = Flag(); break;
                    case "inbox": web["AllowInbox"] = Flag(); break;
                    case "max-upload":
                        if (!int.TryParse(value, out var megabytes) || megabytes < 1 || megabytes > 100000) { Console.Error.WriteLine("Megabytes entre 1 y 100000."); return 2; }
                        web["MaxUploadMB"] = megabytes; break;
                    case "port":
                        if (!int.TryParse(value, out var port) || port < 1024 || port > 65535) { Console.Error.WriteLine("Puerto entre 1024 y 65535."); return 2; }
                        web["Port"] = port; break;
                    case "publish":
                        var array = new JsonArray();
                        foreach (var n in value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0)) array.Add(n);
                        web["PublishedIndexes"] = array; break;
                    default: Console.Error.WriteLine("Clave web desconocida."); return 2;
                }
                node["Web"] = web;
            }
            else if (key.StartsWith("limit."))
            {
                var name = LimitNames.FirstOrDefault(n => string.Equals(n, o.Words[1].Substring(6), StringComparison.OrdinalIgnoreCase));
                if (name == null || !long.TryParse(value, out var number) || number < 0) { Console.Error.WriteLine("Límite no válido (" + string.Join(", ", LimitNames) + "; número ≥ 0, 0 = sin límite)."); return 2; }
                var limits = node["Limits"] as JsonObject ?? new JsonObject();
                limits[name] = number;
                node["Limits"] = limits;
            }
            else if (key == "markdown.css")
            {
                var config = LoadConfigNode(env);
                if (value.Trim().Length == 0 || value.Trim() == MarkdownView.DefaultCss.Trim()) config.Remove("MarkdownCss"); else config["MarkdownCss"] = value;
                SaveConfigNode(env, config);
            }
            else if (key == "text-extensions")
            {
                var array = new JsonArray();
                foreach (var e in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().TrimStart('.').ToLowerInvariant()).Distinct()) array.Add(e);
                node["ExtraTextExtensions"] = array;
            }
            else { Console.Error.WriteLine("Clave desconocida: " + o.Words[1]); return 2; }

            SaveMachineNode(env, node);
            if (key != "inbox") Console.WriteLine("Guardado.");
            return 0;
        }
    }
}
