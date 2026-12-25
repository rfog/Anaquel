using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anaquel.Core.Cli
{
    // OCR and feed-folder settings: they live in the same file the Windows app uses for them (the shared one when there is one, config.json otherwise)
    internal static partial class Commands
    {
        static string ConfigFileOf(Env env) => RulesStore.SharedFile(env) ?? Path.Combine(env.DataDir, "config.json");

        static JsonObject LoadConfigNode(Env env)
        {
            var file = ConfigFileOf(env);
            try { if (File.Exists(file)) return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
            catch (JsonException) { }
            return new JsonObject();
        }

        static void SaveConfigNode(Env env, JsonObject node)
        {
            var file = ConfigFileOf(env);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        /// <summary>The OCR languages of the app by their 2-letter key and what Tesseract calls them.</summary>
        static readonly Dictionary<string, string> OcrLanguageCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["es"] = "spa", ["en"] = "eng", ["fr"] = "fra", ["de"] = "deu", ["it"] = "ita", ["pt"] = "por", ["nl"] = "nld" };

        /// <summary>«spa+eng», «es,en» or «de» to the Tesseract list; unknown words pass through untouched.</summary>
        public static string ToTesseractLanguages(string wanted) =>
            string.Join("+", (wanted ?? "").Split(new[] { '+', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(w => OcrLanguageCodes.TryGetValue(w, out var code) ? code : w).Distinct());

        sealed class OcrConfig
        {
            public bool AutoOnIndex; public bool Spanish = true, English = true, French = true; public int MaxPages;
            /// <summary>The active languages of the newer app (2-letter keys, at most three); empty = the three flags decide.</summary>
            public List<string> Active = new List<string>();
            /// <summary>PDF of a folder of scanned pages (same keys as the Windows app): text weight 0 thin / 1 normal / 2 bold, background quality 0 compact / 1 normal / 2 fine.</summary>
            public int ScanThickness = 1, ScanBackground = 1; public bool ScanRemoveSpecks = true;
        }

        static OcrConfig LoadOcrConfig(Env env)
        {
            var result = new OcrConfig();
            if (LoadConfigNode(env)["Ocr"] is JsonObject o)
            {
                bool Flag(string name, bool fallback) => o[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
                result.AutoOnIndex = Flag("AutoOnIndex", false);
                result.Spanish = Flag("Spanish", true); result.English = Flag("English", true); result.French = Flag("French", true);
                if (o["Active"] is JsonArray active) result.Active = active.Select(a => a?.GetValue<string>() ?? "").Where(a => OcrLanguageCodes.ContainsKey(a)).Select(a => a.ToLowerInvariant()).Distinct().Take(3).ToList();
                result.MaxPages = o["MaxPages"] is JsonValue p && p.TryGetValue<int>(out var n) ? n : 0;
                int Level(string name) => o[name] is JsonValue v && v.TryGetValue<int>(out var level) ? Math.Max(0, Math.Min(2, level)) : 1;
                result.ScanThickness = Level("ScanThickness"); result.ScanBackground = Level("ScanBackground");
                result.ScanRemoveSpecks = Flag("ScanRemoveSpecks", true);
            }
            return result;
        }

        static string ToTesseractLanguagesOr(string wanted, Env env) => string.IsNullOrWhiteSpace(wanted) ? ConfiguredOcrLanguages(env) : ToTesseractLanguages(wanted);

        /// <summary>Tesseract language list from the settings (spa+eng+fra by default).</summary>
        static string ConfiguredOcrLanguages(Env env)
        {
            var c = LoadOcrConfig(env);
            if (c.Active.Count > 0) return string.Join("+", c.Active.Select(a => OcrLanguageCodes[a]));
            var list = new[] { c.Spanish ? "spa" : null, c.English ? "eng" : null, c.French ? "fra" : null }.Where(l => l != null).ToArray();
            return list.Length == 0 ? "spa+eng+fra" : string.Join("+", list);
        }

        /// <summary>Handles the «ocr.*» and «feeds.*» keys of «settings set»; false when the key is not one of them.</summary>
        static bool TrySetOcrOrFeeds(Env env, string key, string value, out int exitCode)
        {
            exitCode = 0;
            bool Flag() => value.Equals("on", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
            var node = LoadConfigNode(env);
            if (key.StartsWith("ocr."))
            {
                var ocr = node["Ocr"] as JsonObject ?? new JsonObject();
                switch (key.Substring(4))
                {
                    case "auto": ocr["AutoOnIndex"] = Flag(); break;
                    case "spa": ocr["Spanish"] = Flag(); break;
                    case "eng": ocr["English"] = Flag(); break;
                    case "fra": ocr["French"] = Flag(); break;
                    case "active":
                    {
                        var keys = value.Split(new[] { ',', ' ', '+' }, StringSplitOptions.RemoveEmptyEntries).Select(k => k.ToLowerInvariant()).Distinct().ToList();
                        if (keys.Any(k => !OcrLanguageCodes.ContainsKey(k)) || keys.Count > 3) { Console.Error.WriteLine("Idiomas: hasta tres de " + string.Join(", ", OcrLanguageCodes.Keys) + "."); exitCode = 2; return true; }
                        var array = new JsonArray(); foreach (var k in keys) array.Add(k);
                        ocr["Active"] = array;
                        ocr["Spanish"] = keys.Contains("es"); ocr["English"] = keys.Contains("en"); ocr["French"] = keys.Contains("fr"); // the flags stay in step for the older versions
                        break;
                    }
                    case "max-pages":
                        if (!int.TryParse(value, out var pages) || pages < 0) { Console.Error.WriteLine("Páginas: un número ≥ 0 (0 = todas)."); exitCode = 2; return true; }
                        ocr["MaxPages"] = pages; break;
                    case "thickness":
                    case "background":
                        {
                            // «thin|normal|bold» / «compact|normal|fine» or 0-2
                            var names = key == "ocr.thickness" ? new[] { "thin", "normal", "bold" } : new[] { "compact", "normal", "fine" };
                            var level = Array.FindIndex(names, x => x.Equals(value, StringComparison.OrdinalIgnoreCase));
                            if (level < 0 && !(int.TryParse(value, out level) && level >= 0 && level <= 2)) { Console.Error.WriteLine(key + ": " + string.Join(", ", names) + " (o 0, 1, 2)."); exitCode = 2; return true; }
                            ocr[key == "ocr.thickness" ? "ScanThickness" : "ScanBackground"] = level; break;
                        }
                    case "specks": ocr["ScanRemoveSpecks"] = Flag(); break;
                    default: Console.Error.WriteLine("Clave ocr desconocida."); exitCode = 2; return true;
                }
                node["Ocr"] = ocr;
            }
            else if (key.StartsWith("feeds."))
            {
                switch (key.Substring(6))
                {
                    case "pdf-folder":
                        if (value.Length > 0 && !Directory.Exists(PathAlias.Resolve(value, env.Machine.Roots))) { Console.Error.WriteLine("No existe esa carpeta."); exitCode = 2; return true; }
                        node["FeedPdfFolder"] = value; break;
                    case "css": node["FeedCustomCss"] = value; break;
                    case "auto-read": node["FeedAutoReadOnNext"] = Flag(); break;
                    default: Console.Error.WriteLine("Clave feeds desconocida."); exitCode = 2; return true;
                }
            }
            else return false;
            SaveConfigNode(env, node);
            Console.WriteLine("Guardado.");
            return true;
        }

        /// <summary>Where the user drops the tessdata_best models; the distribution packages ship the fast ones.</summary>
        public static string BestModelsDir(Env env) => Path.Combine(env.DataDir, "tessdata");

        static bool HasBestModels(Env env) => Directory.Exists(BestModelsDir(env)) && Directory.EnumerateFiles(BestModelsDir(env), "*.traineddata").Any();

        /// <summary>Tesseract (child processes inherit the variable) reads its models from the data folder when it holds any; otherwise from the system ones.</summary>
        public static void UseBestTesseractModels(Env env)
        {
            if (HasBestModels(env)) Environment.SetEnvironmentVariable("TESSDATA_PREFIX", BestModelsDir(env));
        }

        static object OcrAndFeedsForShow(Env env)
        {
            var c = LoadOcrConfig(env);
            var node = LoadConfigNode(env);
            string Text(string name) => node[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            return new
            {
                ocr = new { active = c.Active.Count > 0 ? c.Active : new[] { c.Spanish ? "es" : null, c.English ? "en" : null, c.French ? "fr" : null }.Where(k => k != null).ToList(), auto = c.AutoOnIndex, spa = c.Spanish, eng = c.English, fra = c.French, maxPages = c.MaxPages, thickness = c.ScanThickness, background = c.ScanBackground, specks = c.ScanRemoveSpecks, available = Tools.Exists("tesseract") && Tools.Exists("pdftoppm"), bestModels = HasBestModels(env), modelsDir = BestModelsDir(env) },
                feeds = new { pdfFolder = Text("FeedPdfFolder"), css = Text("FeedCustomCss"), autoRead = node["FeedAutoReadOnNext"] is JsonValue ar && ar.TryGetValue<bool>(out var arb) && arb },
            };
        }
    }
}
