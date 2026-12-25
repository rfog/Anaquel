using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anaquel
{
    /// <summary>
    /// Per-computer part of the sync setup, never shared: where the shared file lives and the folder aliases of this machine
    /// ({Cloud} can be D:\Cloud here and C:\Users\x\Cloud on the other PC), so the same settings work on both.
    /// </summary>
    internal sealed class MachineSettings
    {
        /// <summary>Folder (inside a synced drive) holding anaquel-shared.json. Empty = settings are not shared.</summary>
        public string SharedFolder { get; set; } = "";

        public Dictionary<string, string> Roots { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Web interface (port, scope, published indexes). Per computer, like everything in this file.</summary>
        public WebSettings Web { get; set; } = new WebSettings();

        /// <summary>
        /// When indexing, download the files that are only in the cloud if they are new or changed (they are never removed from the index either way).
        /// Per computer: it can fill the disk of a small one.
        /// </summary>
        public bool DownloadOnlineFiles { get; set; }

        /// <summary>A full index pass writes the new files by name first and reads their content afterwards, saving in batches (huge or cloud-mounted bases). Per computer.</summary>
        public bool NamesFirst { get; set; }

        static string FilePath => Path.Combine(Config.Dir, "machine.json");

        static MachineSettings _current;
        static DateTime _currentStamp;

        /// <summary>Cached copy for code that asks often (index names); re-read only when the file changed.</summary>
        public static MachineSettings Current
        {
            get
            {
                var stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
                if (_current == null || stamp != _currentStamp) { _current = Load(); _currentStamp = stamp; }
                return _current;
            }
        }

        public static MachineSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonSerializer.Deserialize<MachineSettings>(File.ReadAllText(FilePath)) ?? new MachineSettings();
                    loaded.Roots = new Dictionary<string, string>(loaded.Roots ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
            catch (Exception ex) { App.Log("MachineSettings.Load", ex); }
            return new MachineSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Config.Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public string SharedFile => string.IsNullOrWhiteSpace(SharedFolder) ? null : Path.Combine(SharedFolder, SharedConfig.FileName);
    }

    /// <summary>The settings two computers have in common, with every path written as {Alias}/sub.</summary>
    internal sealed class SharedSettings
    {
        public int Version { get; set; } = 1;
        public string SavedBy { get; set; } = Environment.MachineName;
        public string SavedAt { get; set; } = "";

        public List<string> Bases { get; set; } = new List<string>();
        public List<string> FavoriteFolders { get; set; } = new List<string>();
        public List<SavedSearch> SavedSearches { get; set; } = new List<SavedSearch>();
        public List<Anaquel.Feeds.FeedSource> FeedSources { get; set; } = new List<Anaquel.Feeds.FeedSource>();
        public string FeedProfile { get; set; } = "A4";
        public bool FeedOldestFirst { get; set; } = true;
        public bool FeedAutoReadOnNext { get; set; }
        public string FeedCustomCss { get; set; } = "";
        public string FeedPdfFolder { get; set; } = "";
        public string FeedSummaryFolder { get; set; } = "";
        public string CacheFolder { get; set; } = "";
        public string SummaryPrompt { get; set; }
        public string TranslationPrompt { get; set; }
        public bool SuggestFolders { get; set; } = true;
        public AudioSettings Audio { get; set; } = new AudioSettings();
        public SearchSettings Search { get; set; } = new SearchSettings();
        public RulesSettings Rules { get; set; } = new RulesSettings();
        public OcrSettings Ocr { get; set; } = new OcrSettings();
        public PdfAnnotationSettings PdfAnnotations { get; set; } = new PdfAnnotationSettings();
    }

    /// <summary>Reads and writes the shared settings file and converts its paths with this machine's aliases.</summary>
    internal static class SharedConfig
    {
        public const string FileName = "anaquel-shared.json";

        /// <summary>Set when the shared file must not be written (the user chose to load it and the app has not restarted yet).</summary>
        public static bool WriteSuspended { get; set; }

        static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        /// <summary>
        /// The shared settings as this computer last accounted for them (when it read or wrote the file). Writing merges against it (<see cref="SharedMerge"/>), so
        /// only what this computer changed is published and another computer's newer values are not put back to the old ones this one loaded.
        /// </summary>
        static JsonNode _baseline;

        /// <summary>The settings without the stamp of who saved them and when, which is not a setting.</summary>
        static JsonObject Plain(SharedSettings s)
        {
            var node = JsonSerializer.SerializeToNode(s, Options).AsObject();
            node.Remove("SavedAt");
            node.Remove("SavedBy");
            return node;
        }

        // ---- aliases ----

        /// <summary>{Alias}/rest → local path. A path without a known alias is returned unchanged (it is kept as is on the next write).</summary>
        public static string Resolve(string path, IDictionary<string, string> roots)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '{') return path;
            var end = path.IndexOf('}');
            if (end < 0) return path;
            if (!roots.TryGetValue(path.Substring(1, end - 1), out var root) || string.IsNullOrWhiteSpace(root)) return path;
            var rest = path.Substring(end + 1).TrimStart('/', '\\');
            return rest.Length == 0 ? root : Path.Combine(root, rest.Replace('/', '\\'));
        }

        /// <summary>Local path → {Alias}/rest using the longest alias that contains it; paths outside every alias stay absolute.</summary>
        public static string MakePortable(string path, IDictionary<string, string> roots)
        {
            if (string.IsNullOrEmpty(path) || path[0] == '{') return path;
            string bestAlias = null, bestRoot = null;
            foreach (var pair in roots)
            {
                var root = pair.Value?.TrimEnd('\\', '/');
                if (string.IsNullOrEmpty(root)) continue;
                var inside = path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
                if (inside && (bestRoot == null || root.Length > bestRoot.Length)) { bestAlias = pair.Key; bestRoot = root; }
            }
            if (bestAlias == null) return path;
            var rest = path.Substring(bestRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
            return "{" + bestAlias + "}" + (rest.Length == 0 ? "" : "/" + rest);
        }

        /// <summary>Alias a setting uses that this machine does not define, or null.</summary>
        public static string MissingAlias(string path, IDictionary<string, string> roots)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '{') return null;
            var end = path.IndexOf('}');
            if (end < 0) return null;
            var alias = path.Substring(1, end - 1);
            return roots.ContainsKey(alias) ? null : alias;
        }

        // ---- read / write ----

        static SharedSettings Capture(Config c, IDictionary<string, string> roots)
        {
            string P(string p) => MakePortable(p, roots);
            var audio = Clone(c.Audio);
            audio.InputFolder = P(audio.InputFolder);
            audio.ProcessedFolder = P(audio.ProcessedFolder);
            audio.ToolsFolder = ""; // tools are installed per computer
            var rules = Clone(c.Rules);
            rules.ArchiveFolder = P(rules.ArchiveFolder);
            foreach (var item in rules.Items) item.Destination = P(item.Destination);

            return new SharedSettings
            {
                SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Bases = c.Bases.Select(P).ToList(),
                FavoriteFolders = c.FavoriteFolders.Select(P).ToList(),
                SavedSearches = c.SavedSearches.Select(s => new SavedSearch { Name = s.Name, Query = s.Query, Base = P(s.Base), Folder = P(s.Folder) }).ToList(),
                FeedSources = c.FeedSources.ToList(),
                FeedProfile = c.FeedProfile,
                FeedOldestFirst = c.FeedOldestFirst,
                FeedAutoReadOnNext = c.FeedAutoReadOnNext,
                FeedCustomCss = c.FeedCustomCss,
                FeedPdfFolder = P(c.FeedPdfFolder),
                FeedSummaryFolder = P(c.FeedSummaryFolder),
                CacheFolder = P(c.CacheFolder),
                SummaryPrompt = c.SummaryPrompt,
                TranslationPrompt = c.TranslationPrompt,
                SuggestFolders = c.SuggestFolders,
                Audio = audio,
                Search = Clone(c.Search),
                Rules = rules,
                Ocr = Clone(c.Ocr),
                PdfAnnotations = Clone(c.PdfAnnotations),
            };
        }

        static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value));

        /// <summary>Overlays the shared file (if this machine uses one and it exists) on a freshly loaded configuration.</summary>
        public static void ApplyTo(Config c)
        {
            try
            {
                var machine = MachineSettings.Load();
                var file = machine.SharedFile;
                if (file == null || !File.Exists(file)) return;
                var s = JsonSerializer.Deserialize<SharedSettings>(File.ReadAllText(file));
                if (s == null) return;

                var roots = machine.Roots;
                string R(string p) => Resolve(p, roots);
                c.Bases = s.Bases.Select(R).ToList();
                c.FavoriteFolders = s.FavoriteFolders.Select(R).ToList();
                c.SavedSearches = s.SavedSearches.Select(x => new SavedSearch { Name = x.Name, Query = x.Query, Base = R(x.Base), Folder = R(x.Folder) }).ToList();
                c.FeedSources = s.FeedSources;
                c.FeedProfile = s.FeedProfile;
                c.FeedOldestFirst = s.FeedOldestFirst;
                c.FeedAutoReadOnNext = s.FeedAutoReadOnNext;
                c.FeedCustomCss = s.FeedCustomCss;
                c.FeedPdfFolder = R(s.FeedPdfFolder);
                c.FeedSummaryFolder = R(s.FeedSummaryFolder);
                c.CacheFolder = R(s.CacheFolder);
                c.SummaryPrompt = s.SummaryPrompt;
                c.TranslationPrompt = s.TranslationPrompt;
                c.SuggestFolders = s.SuggestFolders;
                if (s.Audio != null)
                {
                    s.Audio.InputFolder = R(s.Audio.InputFolder);
                    s.Audio.ProcessedFolder = R(s.Audio.ProcessedFolder);
                    s.Audio.ToolsFolder = c.Audio.ToolsFolder; // per computer
                    c.Audio = s.Audio;
                }
                c.Search = s.Search ?? c.Search;
                if (s.Rules != null)
                {
                    s.Rules.ArchiveFolder = R(s.Rules.ArchiveFolder);
                    foreach (var item in s.Rules.Items) item.Destination = R(item.Destination);
                    c.Rules = s.Rules;
                }
                c.Ocr = s.Ocr ?? c.Ocr;
                c.PdfAnnotations = s.PdfAnnotations ?? c.PdfAnnotations;
                _baseline = Plain(Capture(c, roots)); // what this computer now has accounted for
                AppLog.Info("Configuración compartida cargada de " + file + " (guardada por " + s.SavedBy + " el " + s.SavedAt + ")");
            }
            catch (Exception ex) { App.Log("SharedConfig.ApplyTo", ex); }
        }

        /// <summary>Writes the shared file after the local one is saved. Skipped when nothing changed, so the sync client has nothing to upload.</summary>
        public static void Write(Config c)
        {
            if (WriteSuspended) return;
            try
            {
                var machine = MachineSettings.Load();
                var file = machine.SharedFile;
                if (file == null) return;

                var snapshot = Capture(c, machine.Roots);
                var local = Plain(snapshot);
                JsonObject disk = null;
                if (File.Exists(file))
                {
                    try
                    {
                        disk = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
                        disk?.Remove("SavedAt");
                        disk?.Remove("SavedBy");
                    }
                    catch (Exception) { disk = null; } // unreadable: replace it
                }

                // Publish only what this computer changed since it last read or wrote the file; the rest stays as another computer left it.
                // The result is written as JSON, never through SharedSettings: keys this class lacks (the Mac's, a newer version's) would be dropped.
                JsonNode merged = local;
                if (disk != null && _baseline != null)
                {
                    merged = SharedMerge.Merge(_baseline, local, disk);
                    if (!JsonNode.DeepEquals(merged, SharedMerge.Overlay(disk, local))) AppLog.Info("Configuración compartida: se respetan los cambios que otro equipo hizo en el fichero desde que se leyó");
                }
                else if (disk != null) merged = SharedMerge.Overlay(disk, local);
                if (disk != null && JsonNode.DeepEquals(merged, disk)) return; // nothing to publish

                var toWrite = new JsonObject
                {
                    ["Version"] = merged["Version"]?.DeepClone() ?? snapshot.Version,
                    ["SavedBy"] = Environment.MachineName,
                    ["SavedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };
                foreach (var pair in merged.AsObject())
                    if (pair.Key != "Version") toWrite[pair.Key] = pair.Value?.DeepClone();

                Directory.CreateDirectory(machine.SharedFolder);
                // Temp name + rename, so the sync client never uploads a half-written file
                var tmp = Path.Combine(machine.SharedFolder, "~" + FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(tmp, toWrite.ToJsonString(Options));
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
                _baseline = local;
                AppLog.Info("Configuración compartida guardada en " + file);
            }
            catch (Exception ex) { App.Log("SharedConfig.Write", ex); }
        }

        /// <summary>Aliases the shared file uses that this computer does not define (their folders will not be found here).</summary>
        public static List<string> MissingAliases(MachineSettings machine)
        {
            var found = new List<string>();
            try
            {
                var file = machine.SharedFile;
                if (file == null || !File.Exists(file)) return found;
                var s = JsonSerializer.Deserialize<SharedSettings>(File.ReadAllText(file));
                var paths = s.Bases.Concat(s.FavoriteFolders).Concat(s.SavedSearches.Select(x => x.Base)).Concat(new[] { s.CacheFolder, s.FeedPdfFolder, s.FeedSummaryFolder, s.Audio?.InputFolder, s.Audio?.ProcessedFolder, s.Rules?.ArchiveFolder });
                foreach (var p in paths)
                {
                    var alias = MissingAlias(p, machine.Roots);
                    if (alias != null && !found.Contains(alias, StringComparer.OrdinalIgnoreCase)) found.Add(alias);
                }
            }
            catch (Exception ex) { App.Log("SharedConfig.MissingAliases", ex); }
            return found;
        }
    }
}
