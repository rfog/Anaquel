using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Anaquel
{
    /// <summary>
    /// An ePub as one scrolling page for the preview: the book is unpacked once (cached in the profile), and the chapters of the spine are joined, in order,
    /// into a single HTML document that keeps the book's own style sheets, images and fonts (served from the unpacked folder through a virtual host name).
    /// The book is third-party content: scripts, frames, forms and event handlers are removed and the page carries a policy that forbids scripts anyway.
    /// Links between chapters become links inside the page; a contents list opens at the top.
    /// </summary>
    internal static class EpubPage
    {
        public const string PageName = "aq-preview.html";
        const long MaxUnpackedBytes = 1500L * 1024 * 1024;
        /// <summary>Raise when the page Build writes changes, so books unpacked by an older version are built again.</summary>
        const string PageVersion = "2";
        static readonly Regex Scheme = new Regex("^[a-zA-Z][a-zA-Z0-9+.-]*:", RegexOptions.Compiled);

        public sealed class Result
        {
            public string Folder { get; set; }
            public string Host { get; set; }
            public string Title { get; set; }
            public int Chapters { get; set; }
        }

        /// <summary>The unpacked book and its page; reused when the file has not changed.</summary>
        public static Result Prepare(string epub, string cacheRoot)
        {
            var info = new FileInfo(epub);
            string key;
            using (var sha = SHA1.Create())
                key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(epub.ToLowerInvariant() + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            var folder = Path.Combine(cacheRoot, "epub-" + key);
            var host = "epub-" + key + ".anaquel.local";
            var page = Path.Combine(folder, PageName);
            var titleFile = Path.Combine(folder, "aq-title.txt");

            if (File.Exists(page) && File.Exists(titleFile) && File.ReadAllLines(titleFile, Encoding.UTF8).Skip(2).FirstOrDefault() == PageVersion)
            {
                var lines = File.ReadAllLines(titleFile, Encoding.UTF8);
                return new Result { Folder = folder, Host = host, Title = lines.Length > 0 ? lines[0] : Path.GetFileNameWithoutExtension(epub), Chapters = lines.Length > 1 ? int.Parse(lines[1]) : 0 };
            }

            Prune(cacheRoot, folder);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            Unpack(epub, folder);
            var result = Build(folder, host, Path.GetFileNameWithoutExtension(epub));
            File.WriteAllText(titleFile, result.Title.Replace('\n', ' ') + "\n" + result.Chapters + "\n" + PageVersion, new UTF8Encoding(false));
            return result;
        }

        /// <summary>Unpacked books older than two weeks are deleted; they come back from the file when needed.</summary>
        static void Prune(string cacheRoot, string keep)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(cacheRoot, "epub-*"))
                    if (!string.Equals(dir, keep, StringComparison.OrdinalIgnoreCase) && Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-14)) Directory.Delete(dir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void Unpack(string epub, string folder)
        {
            var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            long total = 0;
            using (var zip = ZipFile.OpenRead(epub))
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // a folder entry
                    var target = Path.GetFullPath(Path.Combine(folder, entry.FullName.Replace('/', '\\')));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // «..» in a name: never write outside the folder
                    total += entry.Length;
                    if (total > MaxUnpackedBytes) throw new InvalidDataException("El ePub descomprimido es demasiado grande para la vista previa.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, true);
                }
        }

        static XNamespace Opf = "http://www.idpf.org/2007/opf";

        static Result Build(string folder, string host, string fallbackTitle)
        {
            var container = Path.Combine(folder, "META-INF", "container.xml");
            if (!File.Exists(container)) throw new InvalidDataException("No es un ePub válido (falta META-INF/container.xml).");
            var rootfile = XDocument.Load(container).Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
            var opfRel = rootfile == null ? null : (string)rootfile.Attribute("full-path");
            if (string.IsNullOrEmpty(opfRel)) throw new InvalidDataException("El ePub no indica su fichero de contenido.");
            var opfPath = Path.Combine(folder, Uri.UnescapeDataString(opfRel).Replace('/', '\\'));
            var opf = XDocument.Load(opfPath);
            var opfDir = Path.GetDirectoryName(opfRel.Replace('\\', '/'))?.Replace('\\', '/') ?? "";

            var title = opf.Descendants().Where(e => e.Name.LocalName == "title").Select(e => e.Value.Trim()).FirstOrDefault(t => t.Length > 0) ?? fallbackTitle;
            var manifest = opf.Descendants(Opf + "item").ToDictionary(i => (string)i.Attribute("id") ?? "", i => (string)i.Attribute("href") ?? "", StringComparer.Ordinal);
            var spine = opf.Descendants(Opf + "itemref").Select(r => (string)r.Attribute("idref")).Where(id => id != null && manifest.ContainsKey(id)).ToList();

            // Chapter files in reading order, with their path from the root of the book
            var chapters = new List<string>();
            foreach (var id in spine)
            {
                var path = Normalise(opfDir, manifest[id], out var ignored);
                if (File.Exists(Path.Combine(folder, path.Replace('/', '\\')))) chapters.Add(path);
            }
            if (chapters.Count == 0) throw new InvalidDataException("El ePub no tiene capítulos que mostrar.");

            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < chapters.Count; i++) index[chapters[i]] = i + 1;

            var parser = new HtmlParser();
            var sheets = new List<string>();
            var styles = new StringBuilder();
            var body = new StringBuilder();
            var names = new List<string>();
            for (var i = 0; i < chapters.Count; i++)
            {
                var number = i + 1;
                var dir = chapters[i].Contains('/') ? chapters[i].Substring(0, chapters[i].LastIndexOf('/')) : "";
                var html = File.ReadAllText(Path.Combine(folder, chapters[i].Replace('/', '\\')), Encoding.UTF8);
                var document = parser.ParseDocument(html);

                foreach (var link in document.QuerySelectorAll("link[rel~='stylesheet'][href]"))
                {
                    var rel = Normalise(dir, link.GetAttribute("href"), out var f);
                    if (!Scheme.IsMatch(link.GetAttribute("href")) && !sheets.Contains(rel)) sheets.Add(rel);
                }
                foreach (var style in document.QuerySelectorAll("head style")) styles.Append(style.TextContent).Append('\n');

                var content = document.Body;
                if (content == null) continue;
                foreach (var element in content.QuerySelectorAll("script, iframe, object, embed, form, base, link, meta, style").ToList()) element.Remove();
                foreach (var element in content.QuerySelectorAll("*").ToList())
                {
                    foreach (var attribute in element.Attributes.Where(a => a.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase)).ToList()) element.RemoveAttribute(attribute.Name);
                    var id = element.GetAttribute("id");
                    if (!string.IsNullOrEmpty(id)) element.SetAttribute("id", "c" + number + "-" + id);
                    foreach (var attribute in new[] { "src", "poster" })
                        Rebase(element, attribute, dir, host);
                    if (element.LocalName == "image" || element.LocalName == "use") { Rebase(element, "href", dir, host); Rebase(element, "xlink:href", dir, host); }
                    if (element.LocalName == "a") RewriteLink(element, dir, index, number);
                }

                var name = document.QuerySelector("title")?.TextContent?.Trim();
                if (string.IsNullOrEmpty(name)) name = content.QuerySelector("h1, h2, h3")?.TextContent?.Trim();
                if (string.IsNullOrEmpty(name)) name = "Capítulo " + number;
                names.Add(Regex.Replace(name, @"\s+", " "));
                body.Append("<section id=\"aq-ch-").Append(number).Append("\" class=\"aq-chapter\">").Append(content.InnerHtml).Append("</section>\n");
            }

            var page = new StringBuilder();
            page.Append("<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src https://").Append(host)
                .Append(" data:; style-src 'unsafe-inline' https://").Append(host).Append("; font-src https://").Append(host).Append(" data:; media-src https://").Append(host).Append("\">")
                .Append("<base target=\"_blank\"><title>").Append(WebUtility.HtmlEncode(title)).Append("</title>");
            foreach (var sheet in sheets) page.Append("<link rel=\"stylesheet\" href=\"").Append(Url(host, sheet)).Append("\">");
            if (styles.Length > 0) page.Append("<style>").Append(styles.ToString().Replace("</style", "<\\/style")).Append("</style>");
            // Defaults of the reader go last: a book that styles <body> keeps its fonts and colours, but cannot overflow the pane
            page.Append("<style>:root{color-scheme:light}html{background:#fff}body{max-width:46em;margin-left:auto!important;margin-right:auto!important;padding:0 22px 40px;box-sizing:border-box;overflow-wrap:break-word}")
                .Append("img,svg,video{max-width:100%;height:auto}.aq-chapter{margin-top:2.2em;padding-top:1.2em;border-top:1px solid #8884;scroll-margin-top:40px}")
                .Append(".aq-bar{position:sticky;top:0;z-index:5;background:#fff;border-bottom:1px solid #8886;padding:7px 22px;margin:0 -22px 14px;font:600 13px 'Segoe UI',sans-serif;color:#555}")
                .Append(Anaquel.Feeds.MarkdownView.ContentsCss).Append(".aq-toc ol{list-style:decimal inside}</style>")
                // The list is in the fixed bar, so it can be opened wherever the reading is
                .Append("<body><div class=\"aq-bar aq-head\"><span class=\"aq-name\">").Append(WebUtility.HtmlEncode(title)).Append("</span>")
                .Append("<details class=\"aq-toc\"><summary>Contenido (").Append(chapters.Count).Append(")</summary><ol>");
            for (var i = 0; i < names.Count; i++)
                page.Append("<li><a target=\"_self\" href=\"#aq-ch-").Append(i + 1).Append("\">").Append(WebUtility.HtmlEncode(names[i])).Append("</a></li>");
            page.Append("</ol></details></div>\n").Append(body).Append("</body>");

            File.WriteAllText(Path.Combine(folder, PageName), page.ToString(), new UTF8Encoding(false));
            return new Result { Folder = folder, Host = host, Title = title, Chapters = chapters.Count };
        }

        /// <summary>Joins a relative address to the folder of the chapter and resolves «.» and «..»; the result is a path from the root of the book with «/».</summary>
        static string Normalise(string baseDir, string href, out string fragment)
        {
            fragment = null;
            var h = href ?? "";
            var hash = h.IndexOf('#');
            if (hash >= 0) { fragment = h.Substring(hash + 1); h = h.Substring(0, hash); }
            var query = h.IndexOf('?');
            if (query >= 0) h = h.Substring(0, query);
            try { h = Uri.UnescapeDataString(h); } catch (UriFormatException) { }
            var parts = new List<string>();
            foreach (var segment in ((baseDir ?? "") + "/" + h).Split('/'))
            {
                if (segment.Length == 0 || segment == ".") continue;
                if (segment == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else parts.Add(segment);
            }
            return string.Join("/", parts);
        }

        static string Url(string host, string path) => "https://" + host + "/" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

        static void Rebase(IElement element, string attribute, string dir, string host)
        {
            var value = element.GetAttribute(attribute);
            if (string.IsNullOrWhiteSpace(value) || Scheme.IsMatch(value) || value.StartsWith("#") || value.StartsWith("//")) { if (value != null && Scheme.IsMatch(value) && !value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) element.RemoveAttribute(attribute); return; }
            element.SetAttribute(attribute, Url(host, Normalise(dir, value, out var ignored)));
        }

        static void RewriteLink(IElement anchor, string dir, Dictionary<string, int> index, int number)
        {
            var href = anchor.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href)) return;
            if (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) { anchor.RemoveAttribute("href"); return; }
            if (Scheme.IsMatch(href)) return; // http(s) and mailto open outside (the preview sends target=_blank links to the browser)

            string fragment;
            var path = href.StartsWith("#") ? null : Normalise(dir, href, out fragment);
            fragment = href.IndexOf('#') >= 0 ? href.Substring(href.IndexOf('#') + 1) : null;
            int chapter;
            if (path == null)
            {
                // A link inside its own chapter: the ids of every chapter carry its number as a prefix
                anchor.SetAttribute("href", string.IsNullOrEmpty(fragment) ? "#aq-ch-" + number : "#c" + number + "-" + fragment);
                anchor.SetAttribute("target", "_self");
                return;
            }
            if (index.TryGetValue(path, out chapter))
            {
                anchor.SetAttribute("href", string.IsNullOrEmpty(fragment) ? "#aq-ch-" + chapter : "#c" + chapter + "-" + fragment);
                anchor.SetAttribute("target", "_self");
            }
            else anchor.RemoveAttribute("href");
        }
    }
}
