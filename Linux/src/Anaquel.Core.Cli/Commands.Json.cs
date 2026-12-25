using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Anaquel.Search;
using Anaquel.Search.Indexing;
using Anaquel.Search.Extraction;
using Anaquel.Search.Searching;

namespace Anaquel.Core.Cli
{
    // Machine-readable output for the desktop shell (it runs this program and reads JSON): one object per run, on a single line
    internal static partial class Commands
    {
        static readonly JsonSerializerOptions JsonOut = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        static int PrintJson(object value) { Console.WriteLine(JsonSerializer.Serialize(value, JsonOut)); return 0; }

        /// <summary>The bases this computer knows: the configured ones and every index found in the store (made with --base or copied from another computer).</summary>
        static List<IndexDefinition> KnownBases(Env env)
        {
            var all = env.AllDefinitions();
            foreach (var found in Selected(env, new Options(), onlyWithIndex: true))
                if (!all.Any(d => string.Equals(env.DirectoryFor(d), env.DirectoryFor(found), StringComparison.OrdinalIgnoreCase))) all.Add(found);
            return all;
        }

        public static int WhereJsonOutput(Env env) => PrintJson(new
        {
            dataDir = env.DataDir,
            storeDir = env.StoreDir,
            inbox = env.InboxPath,
            sharedFolder = env.Machine.SharedFolder ?? "",
            watchFolder = WatchFolderOf(env),
            aliases = env.Machine.Roots,
            favorites = ReadList<string>(env, "FavoriteFolders").Select(f => PathAlias.Resolve(f, env.Machine.Roots)).ToArray(),
            bases = KnownBases(env).Select(d =>
            {
                var meta = IndexMetadata.TryLoad(env.DirectoryFor(d));
                return new
                {
                    name = d.Name,
                    root = d.BaseRoot,
                    exists = Directory.Exists(d.BaseRoot),
                    isInbox = d.PortableId == "{Inbox}",
                    indexed = meta != null,
                    documents = meta?.DocumentCount ?? 0,
                    updated = meta?.LastUpdatedUtc.ToString("o") ?? "",
                };
            }).ToArray(),
        });

        static int SearchJson(SearchResult result, Options o) => PrintJson(new
        {
            total = result.TotalHits,
            terms = result.HighlightTerms,
            hits = result.Hits.Select(h => new
            {
                path = h.FullPath,
                relative = h.RelativePath,
                name = h.FileName,
                extension = h.Extension,
                index = h.IndexName,
                score = h.Score,
                // Asking the disk about every hit is slow on a cloud mount (each folder is a network listing), so it is only done on request
                exists = o.Has("check-exists") ? (bool?)File.Exists(h.FullPath) : null,
                // U+0001 before and U+0002 after every match, as in the web interface
                snippet = h.Snippet ?? "",
            }).ToArray(),
        });

        /// <summary>The text of a document as the index extractors read it, for the shell's preview of formats it cannot show itself (EPUB, Office, RTF, ZIP…).</summary>
        public static int Extract(Env env, Options o)
        {
            if (o.Words.Count != 1) { Console.Error.WriteLine("Uso: extract FICHERO [--max-chars N]"); return 2; }
            var path = Path.GetFullPath(o.Words[0]);
            if (!File.Exists(path)) { Console.Error.WriteLine("No existe " + path); return 2; }
            var registry = LinuxExtractors.Create();
            if (!registry.TryGet(Path.GetExtension(path), out var extractor)) { Console.Error.WriteLine("No hay extractor para «" + Path.GetExtension(path) + "»."); return 1; }

            var text = extractor.ExtractFile(path) ?? "";
            var max = o.GetInt("max-chars", 0);
            if (max > 0 && text.Length > max) text = text.Substring(0, max);
            Console.Out.Write(text);
            return 0;
        }
    }
}
