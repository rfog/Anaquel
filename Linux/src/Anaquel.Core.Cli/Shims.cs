using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Core.Cli;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

// Stand-ins, named like the Windows app's classes, so AskService.cs and AiTasks.cs can be linked unchanged.
namespace Anaquel
{
    /// <summary>The app logs to a file; here warnings go to stderr (they explain a fallback) and info only with ANAQUEL_VERBOSE.</summary>
    internal static class AppLog
    {
        static readonly bool Verbose = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANAQUEL_VERBOSE"));

        public static void Info(string message) { if (Verbose) Console.Error.WriteLine(message); }
        public static void Warn(string message) => Console.Error.WriteLine("Aviso: " + message);
        public static void Warn(string message, Exception ex) => Console.Error.WriteLine("Aviso: " + message + " (" + ex.Message + ")");
    }

    /// <summary>FileIntegrity keeps its saved states under Config.Dir (the data folder); set at startup.</summary>
    internal static class Config
    {
        public static string Dir { get; set; } = "";
    }

    internal static class IndexStorage
    {
        public static string FormatSize(long bytes)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#", c) + " KB"
                : bytes < 1024L * 1024 * 1024 ? (bytes / 1048576.0).ToString("0.#", c) + " MB" : (bytes / 1073741824.0).ToString("0.##", c) + " GB";
        }
    }

    /// <summary>InboxWatcher logs through App.Log / App.Info.</summary>
    internal static class App
    {
        public static void Info(string message) => AppLog.Info(message);
        public static void Log(string where, Exception ex) => AppLog.Warn(where, ex);
    }

    /// <summary>AutoRules resolves «{Nube}/folder» destinations with the app's SharedConfig.</summary>
    internal static class SharedConfig
    {
        public static string Resolve(string path, IDictionary<string, string> roots) => PathAlias.Resolve(path, roots);
    }

    /// <summary>The part of the app's IndexService that AskService uses, over the indexes this core knows.</summary>
    internal sealed class IndexService
    {
        readonly Env _env;
        readonly List<IndexDefinition> _definitions;
        readonly SearchService _search = new SearchService();

        public ExtractorRegistry Extractors { get; } = LinuxExtractors.Create();

        public IndexService(Env env, List<IndexDefinition> definitions) { _env = env; _definitions = definitions; }

        public List<SearchTarget> Targets(IEnumerable<IndexDefinition> scope) =>
            scope.Select(d => new SearchTarget(d.Name, _env.DirectoryFor(d), d.BaseRoot)).ToList();

        public Task<SearchResult> SearchAsync(List<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix = null) =>
            _search.SearchAsync(targets, query, max, ct, folderPrefix);

        /// <summary>The text the index holds for a file, or null (not indexed, or only by name so far).</summary>
        public string TryGetIndexedContent(string fullPath)
        {
            var definition = _definitions
                .Where(d => fullPath.StartsWith(Path.GetFullPath(d.BaseRoot).TrimEnd('/') + "/", StringComparison.Ordinal))
                .OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
            return definition == null ? null : IndexContentReader.TryGetContent(_env.DirectoryFor(definition), definition.BaseRoot, fullPath);
        }
    }
}
