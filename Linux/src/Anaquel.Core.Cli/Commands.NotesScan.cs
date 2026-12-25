using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        sealed class NotesCacheEntry { public long Size { get; set; } public long Ticks { get; set; } public List<PdfNote> Notes { get; set; } = new List<PdfNote>(); }

        /// <summary>
        /// «pdf-notes-scan [--folder CARPETA | --inbox | --base NOMBRE…] --json»: the annotations of the PDFs of a folder (with its subfolders), of the Inbox or of the bases
        /// (the PDFs the indexes know). Each PDF is read once per (size, date): the result is kept in the data folder, with the version of the reader.
        /// </summary>
        public static int PdfNotesScan(Env env, Options o, CancellationToken ct)
        {
            var pdfs = new List<string>();
            if (o.Has("folder")) pdfs.AddRange(Directory.EnumerateFiles(Path.GetFullPath(o.Get("folder")), "*.pdf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }));
            else if (o.Has("inbox")) { if (Directory.Exists(env.InboxPath)) pdfs.AddRange(Directory.EnumerateFiles(env.InboxPath, "*.pdf", SearchOption.TopDirectoryOnly)); }
            else
                foreach (var d in Selected(env, o, onlyWithIndex: true))
                    foreach (var relative in IndexInventory.ReadPaths(env.DirectoryFor(d)).Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
                        pdfs.Add(Path.Combine(d.BaseRoot, relative));

            var cacheFile = Path.Combine(env.DataDir, "notes-cache-v" + PdfAnnotations.FormatVersion + ".json");
            var cache = new Dictionary<string, NotesCacheEntry>(StringComparer.Ordinal);
            try { if (File.Exists(cacheFile)) cache = JsonSerializer.Deserialize<Dictionary<string, NotesCacheEntry>>(File.ReadAllText(cacheFile)) ?? cache; } catch (JsonException) { }

            var results = new List<object>();
            var read = 0; var changed = false;
            foreach (var path in pdfs.Distinct(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                FileInfo info;
                try { info = new FileInfo(path); if (!info.Exists) continue; } catch (IOException) { continue; }
                if (!cache.TryGetValue(path, out var entry) || entry.Size != info.Length || entry.Ticks != info.LastWriteTimeUtc.Ticks)
                {
                    List<PdfNote> notes;
                    try { notes = PdfAnnotations.Read(path); } catch (Exception) { notes = new List<PdfNote>(); }
                    cache[path] = entry = new NotesCacheEntry { Size = info.Length, Ticks = info.LastWriteTimeUtc.Ticks, Notes = notes };
                    changed = true; read++;
                }
                if (entry.Notes.Count > 0) results.Add(new { path, notes = entry.Notes.Select(n => new { page = n.Page, kind = n.Kind, quote = n.Quote, comment = n.Comment }).ToArray() });
            }
            if (changed)
            {
                Directory.CreateDirectory(env.DataDir);
                var staging = cacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(staging, JsonSerializer.Serialize(cache));
                File.Move(staging, cacheFile, overwrite: true);
            }
            return PrintJson(new { ok = true, scanned = pdfs.Count, read, documents = results.ToArray() });
        }
    }
}
