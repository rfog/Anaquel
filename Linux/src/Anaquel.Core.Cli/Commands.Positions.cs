using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anaquel.Core.Cli
{
    // Where the reading of a PDF of the Inbox stopped: the same file and format as the Windows app (anaquel-pdf-positions.json in the shared folder; key = path
    // inside the Inbox with «/»; no entry on page 1), so a PDF resumes on the page where it was left on either computer
    internal static partial class Commands
    {
        const int MaxPositions = 100;

        static string PositionsFile(Env env) =>
            string.IsNullOrWhiteSpace(env.Machine.SharedFolder) ? Path.Combine(env.DataDir, "pdf-positions.json") : Path.Combine(env.Machine.SharedFolder, "anaquel-pdf-positions.json");

        static string PositionKey(Env env, string path)
        {
            var inbox = Path.GetFullPath(env.InboxPath).TrimEnd('/');
            var full = Path.GetFullPath(path);
            return full.StartsWith(inbox + "/", StringComparison.Ordinal) ? full.Substring(inbox.Length + 1) : null;
        }

        static JsonObject ReadPositions(string file)
        {
            try { if (File.Exists(file)) return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
            catch (JsonException) { }
            return new JsonObject();
        }

        /// <summary>«pdf-position FICHERO» prints the remembered page (--json: {page,total}); «pdf-position FICHERO --set 12 --total 80» remembers it. Only for files of the Inbox.</summary>
        public static int PdfPosition(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: pdf-position FICHERO [--set PÁGINA --total N] [--json]"); return 2; }
            var key = PositionKey(env, o.Words[0]);
            if (key == null) { if (o.Has("json")) PrintJson(new { page = 0, total = 0 }); return 0; } // outside the Inbox nothing is remembered
            var file = PositionsFile(env);
            var map = ReadPositions(file);
            var existing = map.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

            if (!o.Has("set"))
            {
                var page = existing.Value?["Page"]?.GetValue<int>() ?? 0;
                var total = existing.Value?["Total"]?.GetValue<int>() ?? 0;
                if (o.Has("json")) return PrintJson(new { page = page > 1 ? page : 0, total });
                Console.WriteLine(page > 1 ? page.ToString() : "0");
                return 0;
            }

            var set = o.GetInt("set", 1);
            var count = o.GetInt("total", 0);
            if (count <= 0) return 0;
            if (existing.Key != null) map.Remove(existing.Key);
            if (set > 1)
            {
                map[key] = new JsonObject { ["Page"] = Math.Min(set, count), ["Total"] = count, ["Updated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
                foreach (var old in map.OrderByDescending(p => p.Value?["Updated"]?.GetValue<string>() ?? "").Skip(MaxPositions).Select(p => p.Key).ToList()) map.Remove(old);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var staging = Path.Combine(Path.GetDirectoryName(file), "~" + Path.GetFileName(file) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(staging, map.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
            return 0;
        }
    }
}

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>
        /// «md-position FICHERO --json» prints where the reading of a note of the Inbox stopped ({block, within}, 0 = the start); «md-position FICHERO --set BLOQUE --total N --within 0.4»
        /// remembers it (block 0 forgets it). Same file and entry format as the Windows app: block = Page, with «Within».
        /// </summary>
        public static int MdPosition(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: md-position FICHERO [--set BLOQUE --total N --within F] [--json]"); return 2; }
            var key = PositionKey(env, o.Words[0]);
            if (key == null || !o.Words[0].EndsWith(".md", StringComparison.OrdinalIgnoreCase)) { if (o.Has("json")) PrintJson(new { block = 0, within = 0.0 }); return 0; }
            var file = PositionsFile(env);
            var map = ReadPositions(file);
            var existing = map.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

            if (!o.Has("set"))
            {
                var block = existing.Value?["Page"]?.GetValue<int>() ?? 0;
                var within = existing.Value?["Within"]?.GetValue<double>() ?? 0.0;
                return PrintJson(new { block = block > 0 ? block : 0, within = block > 0 ? within : 0.0 });
            }

            var set = o.GetInt("set", 0);
            var count = o.GetInt("total", 0);
            if (count <= 0) return 0;
            if (existing.Key != null) map.Remove(existing.Key);
            if (set > 0)
            {
                double.TryParse(o.Get("within"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var inside);
                map[key] = new JsonObject { ["Page"] = Math.Min(set, count), ["Total"] = count, ["Within"] = Math.Round(Math.Max(0, Math.Min(1, inside)), 4), ["Updated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
                foreach (var old in map.OrderByDescending(p => p.Value?["Updated"]?.GetValue<string>() ?? "").Skip(MaxPositions).Select(p => p.Key).ToList()) map.Remove(old);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var staging = Path.Combine(Path.GetDirectoryName(file), "~" + Path.GetFileName(file) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(staging, map.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
            return 0;
        }
    }
}
