using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Remote;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Searching;

namespace Anaquel.Core.Cli
{
    // What the web may do with the Inbox, as the Windows app offers it: receive files and notes, list the Inbox, preview, and file (move, rename, recycle).
    // The changes are done by the same commands the shell uses, so the index, the undo log and the relations follow.
    internal sealed partial class WebBackend
    {
        // Programs that would run when opened: the Inbox must never collect them from the network
        static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".bat", ".cmd", ".com", ".scr", ".msi", ".msp", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".lnk", ".hta", ".jar", ".reg", ".dll", ".cpl", ".pif", ".appx", ".msix", ".url",
            ".sh", ".desktop", ".run", ".appimage", ".bin",
        };

        WebSettings Web => _env.Machine.Web ?? new WebSettings();

        public bool AllowUploads => Web.AllowUploads;
        public long MaxUploadBytes => Math.Max(1, Web.MaxUploadMB) * 1024L * 1024L;
        public bool AllowInbox => Web.AllowInbox;
        public string PdfViewerFolder => null; // the pdf.js reader of the web is not installed with the Linux core yet
        public byte[] CaCertificate => null;   // HTTPS with its own authority is the Windows app's for now

        public static string TokenFile(Env env) => Path.Combine(env.DataDir, "web-upload-token");

        public string UploadTokenHash => File.Exists(TokenFile(_env)) ? File.ReadAllText(TokenFile(_env)).Trim() : "";

        static string ExtensionFor(string contentType)
        {
            switch ((contentType ?? "").Split(';')[0].Trim().ToLowerInvariant())
            {
                case "application/pdf": return ".pdf";
                case "image/jpeg": return ".jpg";
                case "image/png": return ".png";
                case "image/heic": return ".heic";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                case "text/plain": return ".txt";
                case "text/markdown": return ".md";
                case "text/html": return ".html";
                case "audio/mp4": case "audio/x-m4a": return ".m4a";
                case "audio/wav": case "audio/x-wav": return ".wav";
                case "application/vnd.openxmlformats-officedocument.wordprocessingml.document": return ".docx";
                default: return "";
            }
        }

        public async Task<string> SaveUploadAsync(string name, Stream body, long length, string contentType)
        {
            var leaf = Path.GetFileName((name ?? "").Replace('\\', '/'));
            var ext = new string(Path.GetExtension(leaf).Where(c => char.IsLetterOrDigit(c) || c == '.').ToArray());
            if (ext.Length > 12) ext = "";
            if (ext.Length == 0) ext = ExtensionFor(contentType);
            if (Blocked.Contains(ext)) throw new InvalidOperationException("No se aceptan ficheros de tipo " + ext + ".");
            var stem = FileNames.Sanitize(Path.GetFileNameWithoutExtension(leaf));
            if (stem.Length == 0) stem = "Archivo " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
            if (stem.Length > 150) stem = stem.Substring(0, 150).TrimEnd();

            var inbox = _env.InboxPath;
            Directory.CreateDirectory(inbox);
            var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp"); // the folder monitor ignores ~ files until they are renamed
            long total = 0;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await body.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await file.WriteAsync(buffer, 0, read);
                        total += read;
                    }
                }
                if (total != length) throw new InvalidOperationException("La subida se cortó antes de terminar.");
                var target = FileOps.UniquePath(Path.Combine(inbox, stem + ext), false);
                File.Move(temp, target);
                return Path.GetFileName(target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public async Task<string> SaveNoteAsync(string title, string url, string text, string capture)
        {
            var done = new List<string>();
            if (url.Length > 0 && capture.Length > 0)
            {
                var pdf = capture == "pdf" || capture == "both";
                var markdown = capture == "md" || capture == "both";
                if (!pdf && !markdown) throw new InvalidOperationException("La captura tiene que ser pdf, md o both.");
                var arguments = new List<string> { "capture", url };
                if (pdf) arguments.Add("--pdf");
                if (markdown) arguments.Add("--md");
                var (code, output, error) = await Task.Run(() => RuleRunner.RunSelf(arguments.ToArray()));
                if (code != 0) throw new InvalidOperationException("No se pudo capturar la página: " + (error.Trim().Length > 0 ? error.Trim().Split('\n').Last() : "código " + code));
                done.Add("Página capturada" + (pdf && markdown ? " (PDF y Markdown)" : pdf ? " (PDF)" : " (Markdown)"));
            }

            if (text.Length > 0 || (url.Length > 0 && capture.Length == 0))
            {
                var heading = title.Length > 0 ? title : url.Length > 0 ? new Uri(url).Host : "";
                var first = text.Length > 0 ? text.TrimStart() : heading;
                if (first.StartsWith("#")) first = first.Split('\n')[0].TrimStart('#', ' ');
                first = first.Replace("\r", " ").Replace("\n", " ").Trim();
                var words = FileNames.Sanitize(first.Length > 60 ? first.Substring(0, 60) : first).Trim();
                var inbox = _env.InboxPath;
                Directory.CreateDirectory(inbox);
                var target = FileOps.UniquePath(Path.Combine(inbox, "Nota " + DateTime.Now.ToString("yyyy-MM-dd HH.mm") + (words.Length > 0 ? " - " + words : "") + ".md"), false);

                var md = new StringBuilder();
                md.Append("---\n").Append("capturado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append('\n');
                if (url.Length > 0 || title.Length > 0) md.Append("origen: ").Append((title + (title.Length > 0 && url.Length > 0 ? " — " : "") + url).Replace("\r", " ").Replace("\n", " ")).Append('\n');
                md.Append("---\n\n");
                md.Append(text.Length > 0 ? text : "[" + heading + "](" + url + ")").Append('\n');

                var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllText(temp, md.ToString(), new UTF8Encoding(false));
                    File.Move(temp, target);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                done.Add("Nota guardada: " + Path.GetFileName(target));
            }

            if (done.Count == 0) throw new InvalidOperationException("No hay nada que guardar: faltan el texto o la dirección.");
            return string.Join(" · ", done);
        }

        // ---- filing the Inbox ----

        static bool Listed(FileInfo f) =>
            !f.Name.StartsWith("~") && !f.Name.StartsWith(".") && !new[] { ".tmp", ".part", ".crdownload", ".partial" }.Contains(f.Extension.ToLowerInvariant());

        public IReadOnlyList<WebInboxItem> InboxItems()
        {
            var inbox = _env.InboxPath;
            if (!AllowInbox || !Directory.Exists(inbox)) return new List<WebInboxItem>();
            return new DirectoryInfo(inbox).EnumerateFiles().Where(Listed).OrderByDescending(f => f.LastWriteTimeUtc).Take(500)
                .Select(f => new WebInboxItem { Id = f.Name, Name = f.Name, Extension = f.Extension.ToLowerInvariant(), Size = f.Length, Modified = f.LastWriteTime.ToString("dd/MM/yyyy HH:mm") })
                .ToList();
        }

        public string ResolveInboxFile(string name)
        {
            if (!AllowInbox || string.IsNullOrEmpty(name) || name != Path.GetFileName(name)) return null;
            var full = Path.Combine(_env.InboxPath, name);
            return File.Exists(full) && Listed(new FileInfo(full)) ? full : null;
        }

        string InboxFileOrThrow(string name) => ResolveInboxFile(name) ?? throw new InvalidOperationException("«" + name + "» ya no está en el Inbox.");

        public async Task<WebPreview> InboxPreviewAsync(string name, CancellationToken ct)
        {
            var full = ResolveInboxFile(name);
            if (full == null) return null;
            var text = await Task.Run(() => _extractors.TryGet(Path.GetExtension(full), out var extractor) ? extractor.ExtractFile(full) ?? "" : "", ct);
            var truncated = text.Length > PreviewChars;
            if (truncated) text = text.Substring(0, PreviewChars);
            return new WebPreview { Name = Path.GetFileName(full), Text = text, Matches = new int[0], Truncated = truncated };
        }

        /// <summary>The destination folders of the bases: where the web may file things (never the Inbox itself).</summary>
        WebFolder FolderFor(string path, string kind, string reason)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return null;
            var full = Path.GetFullPath(path).TrimEnd('/');
            var owner = Commands.KnownBasesOf(_env).Where(d => d.PortableId != "{Inbox}")
                .Where(d => { var r = Path.GetFullPath(d.BaseRoot).TrimEnd('/'); return full == r || full.StartsWith(r + "/", StringComparison.Ordinal); })
                .OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
            if (owner == null) return null;
            var root = Path.GetFullPath(owner.BaseRoot).TrimEnd('/');
            var relative = full.Length > root.Length ? full.Substring(root.Length + 1) : "";
            var parent = Path.GetDirectoryName(relative.Replace('/', Path.DirectorySeparatorChar)) ?? "";
            return new WebFolder { Base = owner.Name, Relative = relative, Name = relative.Length == 0 ? owner.Name : Path.GetFileName(full), Where = owner.Name + (parent.Length > 0 ? " › " + parent.Replace(Path.DirectorySeparatorChar, '›') : ""), Kind = kind, Reason = reason };
        }

        string ResolveDestination(string baseName, string relative)
        {
            var owner = Commands.KnownBasesOf(_env).FirstOrDefault(d => d.PortableId != "{Inbox}" && string.Equals(d.Name, baseName, StringComparison.OrdinalIgnoreCase));
            if (owner == null) return null;
            var root = Path.GetFullPath(owner.BaseRoot).TrimEnd('/');
            var full = Path.GetFullPath(Path.Combine(root, (relative ?? "").Replace('\\', '/').TrimStart('/')));
            return (full == root || full.StartsWith(root + "/", StringComparison.Ordinal)) && Directory.Exists(full) ? full : null;
        }

        public async Task<IReadOnlyList<WebFolder>> SuggestDestinationsAsync(string name)
        {
            var file = InboxFileOrThrow(name);
            var result = new List<WebFolder>();
            void Add(WebFolder folder)
            {
                if (folder != null && !result.Any(r => r.Base == folder.Base && string.Equals(r.Relative, folder.Relative, StringComparison.OrdinalIgnoreCase))) result.Add(folder);
            }

            try
            {
                var suggest = Task.Run(() => RuleRunner.RunSelf(new[] { "suggest", file, "--json" }));
                if (await Task.WhenAny(suggest, Task.Delay(TimeSpan.FromSeconds(10))) == suggest && suggest.Result.Code == 0)
                    using (var doc = JsonDocument.Parse(suggest.Result.Output))
                        foreach (var s in doc.RootElement.GetProperty("suggestions").EnumerateArray())
                        {
                            var count = s.GetProperty("count").GetInt32();
                            var examples = s.GetProperty("examples").EnumerateArray().Select(e => e.GetString()).Where(e => !string.IsNullOrEmpty(e)).ToList();
                            Add(FolderFor(s.GetProperty("folder").GetString(), "parecido", "≈ " + count + (count == 1 ? " parecido" : " parecidos") + (examples.Count > 0 ? ": " + string.Join(", ", examples) : "")));
                        }
            }
            catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException) { }

            var (code, output, _) = await Task.Run(() => RuleRunner.RunSelf(new[] { "folders", "--json" }));
            if (code == 0)
                using (var doc = JsonDocument.Parse(output))
                {
                    foreach (var f in doc.RootElement.GetProperty("favorites").EnumerateArray()) Add(FolderFor(f.GetString(), "favorita", ""));
                    foreach (var f in doc.RootElement.GetProperty("recents").EnumerateArray()) Add(FolderFor(f.GetString(), "reciente", ""));
                }
            return result;
        }

        public IReadOnlyList<WebFolder> FindDestinations(string text)
        {
            var tokens = TermMatcher.Normalize(text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (!AllowInbox || tokens.Length == 0) return new List<WebFolder>();
            var (code, output, _) = RuleRunner.RunSelf(new[] { "folders", "--json" });
            if (code != 0) return new List<WebFolder>();
            using var doc = JsonDocument.Parse(output);
            var first = tokens[0];
            return doc.RootElement.GetProperty("folders").EnumerateArray()
                .Select(f => f.GetProperty("path").GetString())
                .Where(p => p != null && !FileOps.IsSameOrInside(p, _env.InboxPath))
                .Select(p => new { Path = p, Key = TermMatcher.Normalize(p), Leaf = TermMatcher.Normalize(Path.GetFileName(p)) })
                .Where(e => tokens.All(t => e.Key.Contains(t)))
                .OrderBy(e => e.Leaf.StartsWith(first, StringComparison.Ordinal) ? 0 : e.Leaf.Contains(first) ? 1 : 2).ThenBy(e => e.Path.Length)
                .Select(e => FolderFor(e.Path, "", "")).Where(f => f != null).Take(30).ToList();
        }

        public async Task<string> MoveFromInboxAsync(string name, string baseName, string relativeFolder)
        {
            var file = InboxFileOrThrow(name);
            var folder = ResolveDestination(baseName, relativeFolder) ?? throw new InvalidOperationException("Esa carpeta ya no existe o no está en una base.");
            var (code, _, error) = await Task.Run(() => RuleRunner.RunSelf(new[] { "move", folder, file }));
            if (code != 0) throw new InvalidOperationException("No se pudo mover: " + (error.Trim().Length > 0 ? error.Trim().Split('\n').Last() : "código " + code));
            return "«" + name + "» movido a " + baseName + (string.IsNullOrEmpty(relativeFolder) ? "" : " › " + relativeFolder.Replace('/', '›'));
        }

        public Task<string> RenameInInboxAsync(string name, string newNameWithoutExtension)
        {
            var file = InboxFileOrThrow(name);
            var clean = (newNameWithoutExtension ?? "").Trim().TrimEnd('.');
            if (clean.Length == 0) throw new InvalidOperationException("Escribe el nombre nuevo.");
            if (clean.Length > 200) throw new InvalidOperationException("El nombre es demasiado largo.");
            if (clean.IndexOfAny(new[] { '/', '\0' }) >= 0) throw new InvalidOperationException("El nombre no puede llevar /");
            var target = Path.Combine(Path.GetDirectoryName(file), clean + Path.GetExtension(file)); // the extension stays: it says what the file is
            if (string.Equals(target, file, StringComparison.Ordinal)) throw new InvalidOperationException("El nombre no ha cambiado.");
            if (File.Exists(target)) throw new InvalidOperationException("Ya hay un «" + Path.GetFileName(target) + "» en el Inbox.");
            File.Move(file, target);
            Relations.Moved(_env, new[] { new KeyValuePair<string, string>(file, target) });
            return Task.FromResult("«" + name + "» ahora se llama «" + Path.GetFileName(target) + "»");
        }

        public async Task<string> RecycleFromInboxAsync(string name)
        {
            var file = InboxFileOrThrow(name);
            var (code, _, error) = await Task.Run(() => RuleRunner.RunSelf(new[] { "trash", file }));
            if (code != 0) throw new InvalidOperationException("No se pudo mandar a la papelera: " + (error.Trim().Length > 0 ? error.Trim().Split('\n').Last() : "código " + code));
            return "«" + name + "» a la papelera";
        }
    }

    internal static partial class Commands
    {
        public static List<IndexDefinition> KnownBasesOf(Env env) => KnownBases(env);
    }
}

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>«web-token»: makes the key for clients that cannot log in (shortcuts, the browser extension): shown once, only its hash is kept (file readable only by this user).</summary>
        public static int WebToken(Env env, Options o)
        {
            var file = WebBackend.TokenFile(env);
            if (o.Has("remove")) { if (File.Exists(file)) File.Delete(file); Console.WriteLine("Clave de subida quitada."); return 0; }
            var token = Anaquel.Remote.UploadToken.Create();
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(file, Anaquel.Remote.UploadToken.Hash(token));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Console.WriteLine("Clave de subida (guárdala: no se vuelve a mostrar; se usa como «Authorization: Bearer CLAVE»):");
            Console.WriteLine(token);
            return 0;
        }
    }
}
