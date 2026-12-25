using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Anaquel.Search;
using Anaquel.Search.Indexing;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// What the Windows app keeps per computer (machine.json): where the shared settings live and where each folder alias ({Nube}) is on THIS computer.
    /// Same file format, so a machine.json written by hand (or copied and edited) works here.
    /// </summary>
    internal sealed class MachineConfig
    {
        public string SharedFolder { get; set; } = "";
        public Dictionary<string, string> Roots { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool NamesFirst { get; set; }

        /// <summary>Custom Inbox folder of this computer (empty = ~/.anaquel/Inbox).</summary>
        public string Inbox { get; set; } = "";

        /// <summary>Extraction limits chosen in the settings (name -> value; see Commands.ApplyLimits).</summary>
        public Dictionary<string, long> Limits { get; set; } = new Dictionary<string, long>();

        public List<string> ExtraTextExtensions { get; set; } = new List<string>();

        /// <summary>Web interface settings of this computer, same shape as the Windows app's «Web» section (the password hash is kept apart).</summary>
        public WebSettings Web { get; set; } = new WebSettings();

        public static MachineConfig Load(string dataDir)
        {
            var path = Path.Combine(dataDir, "machine.json");
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonSerializer.Deserialize<MachineConfig>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new MachineConfig();
                    loaded.Roots = new Dictionary<string, string>(loaded.Roots ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("machine.json: " + ex.Message); }
            return new MachineConfig();
        }
    }

    /// <summary>{Alias}/sub paths, exactly as the Windows app writes them (src\Anaquel.App\SharedConfig.cs), so an index gets the same folder name on every computer.</summary>
    internal static class PathAlias
    {
        public static string Resolve(string path, IDictionary<string, string> roots)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '{') return path;
            var end = path.IndexOf('}');
            if (end < 0) return path;
            if (!roots.TryGetValue(path.Substring(1, end - 1), out var root) || string.IsNullOrWhiteSpace(root)) return path;
            var rest = path.Substring(end + 1).TrimStart('/', '\\');
            return rest.Length == 0 ? root : Path.Combine(root, rest.Replace('\\', Path.DirectorySeparatorChar));
        }

        public static string MakePortable(string path, IDictionary<string, string> roots)
        {
            if (string.IsNullOrEmpty(path) || path[0] == '{') return path;
            string bestAlias = null, bestRoot = null;
            foreach (var pair in roots)
            {
                var root = pair.Value?.TrimEnd('\\', '/');
                if (string.IsNullOrEmpty(root)) continue;
                var inside = path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
                if (inside && (bestRoot == null || root.Length > bestRoot.Length)) { bestAlias = pair.Key; bestRoot = root; }
            }
            if (bestAlias == null) return path;
            var rest = path.Substring(bestRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
            return "{" + bestAlias + "}" + (rest.Length == 0 ? "" : "/" + rest);
        }
    }

    /// <summary>Where this computer keeps things, and the list of bases it indexes.</summary>
    internal sealed class Env
    {
        public string DataDir { get; }
        public string StoreDir { get; set; }
        public MachineConfig Machine { get; }

        public Env(string dataOverride, string storeOverride)
        {
            // ANAQUEL_DATA like the Windows app; otherwise the user data folder: %LOCALAPPDATA%\Anaquel there, ~/.local/share/Anaquel on Linux
            DataDir = !string.IsNullOrEmpty(dataOverride) ? dataOverride
                : Environment.GetEnvironmentVariable("ANAQUEL_DATA") is string d && d.Length > 0 ? d
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anaquel");
            Machine = MachineConfig.Load(DataDir);
            StoreDir = !string.IsNullOrEmpty(storeOverride) ? storeOverride : Path.Combine(DataDir, "Indexes");
        }

        public string InboxPath =>
            Environment.GetEnvironmentVariable("ANAQUEL_INBOX") is string i && i.Length > 0 ? i
            : !string.IsNullOrWhiteSpace(Machine.Inbox) ? Machine.Inbox
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".anaquel", "Inbox");

        /// <summary>The bases: from the shared file when this computer shares settings and the file exists, otherwise from config.json (as the app does).</summary>
        public List<string> Bases()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(Machine.SharedFolder))
                {
                    var shared = Path.Combine(Machine.SharedFolder, "anaquel-shared.json");
                    if (File.Exists(shared))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(shared));
                        if (doc.RootElement.TryGetProperty("Bases", out var bases) && bases.ValueKind == JsonValueKind.Array)
                            return bases.EnumerateArray().Select(b => PathAlias.Resolve(b.GetString() ?? "", Machine.Roots)).Where(b => b.Length > 0).ToList();
                    }
                }
                var config = Path.Combine(DataDir, "config.json");
                if (File.Exists(config))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(config));
                    if (doc.RootElement.TryGetProperty("Bases", out var bases) && bases.ValueKind == JsonValueKind.Array)
                        return bases.EnumerateArray().Select(b => PathAlias.Resolve(b.GetString() ?? "", Machine.Roots)).Where(b => b.Length > 0).ToList();
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("No se pudieron leer las bases: " + ex.Message); }
            return new List<string>();
        }

        /// <summary>The index of a base: its name, and its portable identity (what names the index folder).</summary>
        public IndexDefinition DefinitionFor(string baseRoot)
        {
            var leaf = Path.GetFileName(baseRoot.TrimEnd(Path.DirectorySeparatorChar, '/'));
            return new IndexDefinition
            {
                Name = leaf.Length > 0 ? leaf : baseRoot,
                BaseRoot = baseRoot,
                PortableId = PathAlias.MakePortable(baseRoot, Machine.Roots),
                NamesFirst = Machine.NamesFirst,
            };
        }

        public IndexDefinition InboxDefinition() => new IndexDefinition { Name = "Inbox", BaseRoot = InboxPath, PortableId = "{Inbox}", NamesFirst = Machine.NamesFirst };

        /// <summary>Inbox + every base, in that order.</summary>
        public List<IndexDefinition> AllDefinitions()
        {
            var list = new List<IndexDefinition> { InboxDefinition() };
            list.AddRange(Bases().Select(DefinitionFor));
            return list;
        }

        // Indexes found in the store whose folder name cannot be derived from this computer's aliases (made elsewhere): searched where they are
        readonly Dictionary<IndexDefinition, string> _pinned = new Dictionary<IndexDefinition, string>();

        public void Pin(IndexDefinition definition, string directory) => _pinned[definition] = directory;

        public string DirectoryFor(IndexDefinition definition) => _pinned.TryGetValue(definition, out var dir) ? dir : IndexLocator.GetIndexDirectory(StoreDir, definition);

        /// <summary>
        /// The definition of an index made on another computer, found by its folder. Its BaseRoot is that computer's path (D:\...), so try the
        /// tails of that path under each local alias until the folder name matches (the hash is the proof); otherwise keep it as it is.
        /// </summary>
        public IndexDefinition ForeignDefinition(IndexMetadata meta, string directory)
        {
            var parts = meta.BaseRoot.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                var tail = string.Join("/", parts.Skip(i));
                foreach (var root in Machine.Roots.Values)
                {
                    var candidate = DefinitionFor(Path.Combine(root, tail));
                    candidate.Name = meta.Name;
                    if (string.Equals(DirectoryFor(candidate), directory, StringComparison.OrdinalIgnoreCase)) return candidate;
                }
            }
            var raw = new IndexDefinition { Name = meta.Name, BaseRoot = meta.BaseRoot, PortableId = meta.BaseRoot };
            Pin(raw, directory);
            return raw;
        }

        public bool HasIndex(IndexDefinition definition) => IndexMetadata.TryLoad(DirectoryFor(definition)) != null;
    }
}
