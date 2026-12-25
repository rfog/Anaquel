using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

namespace Anaquel.Feeds;

/// <summary>
/// Converts books and documents to ePub with the command line of Calibre (<c>ebook-convert</c>), when Calibre is installed: one ePub per file, or
/// one ePub from several files. For the second, each file is converted to an OEB folder (Calibre's own intermediate format: an OPF, the HTML, the
/// images and styles) and the folders are put side by side under one OPF whose spine is the files one after another, with a table of contents
/// that has an entry per file; Calibre then writes that single book.
/// </summary>
public static class CalibreConverter
{
    /// <summary>What Calibre can read (its input formats), as extensions with the dot. The ePub itself is left out: converting it to ePub does nothing.</summary>
    public static readonly HashSet<string> InputExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".azw", ".azw1", ".azw3", ".azw4", ".cbz", ".cbr", ".cb7", ".chm", ".djvu", ".docx", ".fb2", ".fbz", ".html", ".htm", ".xhtml", ".htmlz", ".kepub",
        ".lit", ".lrf", ".mobi", ".odt", ".pdb", ".pdf", ".pml", ".prc", ".rb", ".rtf", ".snb", ".tcr", ".txt", ".txtz", ".md", ".markdown", ".textile",
    };

    public static bool CanConvert(string path) => InputExtensions.Contains(Path.GetExtension(path));

    /// <summary>An ePub can be one of the parts of a book made from several files.</summary>
    public static bool CanMerge(string path) => CanConvert(path) || string.Equals(Path.GetExtension(path), ".epub", StringComparison.OrdinalIgnoreCase);

    /// <summary>The first of <paramref name="candidates"/> that exists, else <c>ebook-convert</c> in the PATH; null when Calibre is not installed.</summary>
    public static string Find(IEnumerable<string> candidates)
    {
        foreach (var candidate in candidates ?? new string[0])
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate)) return candidate;

        var names = Path.DirectorySeparatorChar == '\\' ? new[] { "ebook-convert.exe" } : new[] { "ebook-convert" };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            foreach (var name in names)
            {
                try { var full = Path.Combine(directory.Trim('"'), name); if (File.Exists(full)) return full; }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    /// <summary>The name for a book made from several files: what their names share ("Tomo 1", "Tomo 2" → "Tomo"), or the first one and «y otros».</summary>
    public static string MergedName(IList<string> inputs)
    {
        var stems = inputs.Select(Path.GetFileNameWithoutExtension).ToList();
        var common = stems[0];
        foreach (var stem in stems.Skip(1))
        {
            var n = 0;
            while (n < common.Length && n < stem.Length && char.ToLowerInvariant(common[n]) == char.ToLowerInvariant(stem[n])) n++;
            common = common.Substring(0, n);
        }
        common = common.TrimEnd(' ', '-', '_', '.', ',', '(', '[', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9').TrimStart();
        return common.Length >= 4 ? common : stems[0] + " y otros";
    }

    /// <summary>Converts one file (<paramref name="output"/> is an .epub, or a folder name for Calibre's intermediate OEB format). Throws with Calibre's last lines when it fails.</summary>
    public static async Task ConvertAsync(string converter, string input, string output, string title, CancellationToken ct, Action<string> progress = null)
    {
        var args = new StringBuilder();
        args.Append(Quote(input)).Append(' ').Append(Quote(output));
        if (!string.IsNullOrEmpty(title)) args.Append(" --title ").Append(Quote(title));
        await RunAsync(converter, args.ToString(), ct, progress);
    }

    /// <summary>One ePub from several files, in the order given.</summary>
    public static async Task MergeAsync(string converter, IList<string> inputs, string output, string title, string workParent, CancellationToken ct, Action<string> progress = null)
    {
        var work = Path.Combine(workParent, "epub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var books = new List<(string Folder, string Title)>();
            for (var i = 0; i < inputs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var folder = Path.Combine(work, "b" + (i + 1));
                var name = Path.GetFileName(inputs[i]);
                await ConvertAsync(converter, inputs[i], folder, null, ct, line => progress?.Invoke("«" + name + "» (" + (i + 1) + "/" + inputs.Count + "): " + line));
                books.Add((folder, Path.GetFileNameWithoutExtension(inputs[i])));
            }

            progress?.Invoke("Uniendo " + inputs.Count + " ficheros en un solo ePub…");
            var master = WriteMasterOpf(work, books, title);
            await ConvertAsync(converter, master, output, title, ct, progress);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---------- the folder that holds all the books ----------

    static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    static readonly XNamespace Ncx = "http://www.daisy.org/z3986/2005/ncx/";

    static string WriteMasterOpf(string work, List<(string Folder, string Title)> books, string title)
    {
        var manifest = new XElement(Opf + "manifest");
        var spine = new XElement(Opf + "spine", new XAttribute("toc", "ncx"));
        var points = new List<XElement>();
        var order = 0;
        string language = null;

        for (var i = 0; i < books.Count; i++)
        {
            var prefix = "b" + (i + 1);
            var opfPath = Directory.GetFiles(books[i].Folder, "*.opf").FirstOrDefault()
                          ?? throw new InvalidOperationException("Calibre no dejó el libro «" + books[i].Title + "» en su formato intermedio.");
            var opf = XDocument.Load(opfPath);
            var package = opf.Root;
            language = language ?? package.Descendants(Dc + "language").Select(e => e.Value).FirstOrDefault();

            var ncxHref = (string)null;
            foreach (var item in package.Element(Opf + "manifest").Elements(Opf + "item"))
            {
                var type = (string)item.Attribute("media-type");
                var href = (string)item.Attribute("href");
                if (type == "application/x-dtbncx+xml") { ncxHref = href; continue; }
                manifest.Add(new XElement(Opf + "item", new XAttribute("id", prefix + "_" + (string)item.Attribute("id")), new XAttribute("href", prefix + "/" + href), new XAttribute("media-type", type)));
            }

            string firstHref = null;
            foreach (var itemref in package.Element(Opf + "spine").Elements(Opf + "itemref"))
            {
                var id = (string)itemref.Attribute("idref");
                spine.Add(new XElement(Opf + "itemref", new XAttribute("idref", prefix + "_" + id)));
                if (firstHref == null)
                    firstHref = package.Element(Opf + "manifest").Elements(Opf + "item").Where(e => (string)e.Attribute("id") == id).Select(e => (string)e.Attribute("href")).FirstOrDefault();
            }
            if (firstHref == null) continue;

            var entry = NavPoint(prefix, ++order, books[i].Title, prefix + "/" + firstHref);
            // The sections the file already had become the entries below its own
            if (ncxHref != null && File.Exists(Path.Combine(books[i].Folder, ncxHref)))
            {
                var ncx = XDocument.Load(Path.Combine(books[i].Folder, ncxHref));
                var map = ncx.Descendants(Ncx + "navMap").FirstOrDefault();
                if (map != null)
                    foreach (var child in map.Elements(Ncx + "navPoint"))
                    {
                        var label = child.Descendants(Ncx + "text").Select(e => e.Value).FirstOrDefault();
                        var src = (string)child.Element(Ncx + "content")?.Attribute("src");
                        if (!string.IsNullOrWhiteSpace(label) && !string.IsNullOrEmpty(src) && label.Trim() != books[i].Title)
                            entry.Add(NavPoint(prefix + "_" + (order + 1), ++order, label.Trim(), prefix + "/" + src));
                    }
            }
            points.Add(entry);
        }

        manifest.Add(new XElement(Opf + "item", new XAttribute("id", "ncx"), new XAttribute("href", "toc.ncx"), new XAttribute("media-type", "application/x-dtbncx+xml")));
        var uid = "urn:uuid:" + Guid.NewGuid();
        var package2 = new XElement(Opf + "package", new XAttribute("version", "2.0"), new XAttribute("unique-identifier", "uid"),
            new XElement(Opf + "metadata", new XAttribute(XNamespace.Xmlns + "dc", Dc.NamespaceName),
                new XElement(Dc + "title", title ?? "Libro"),
                new XElement(Dc + "language", language ?? "es"),
                new XElement(Dc + "identifier", new XAttribute("id", "uid"), uid)),
            manifest, spine);
        new XDocument(new XDeclaration("1.0", "utf-8", null), package2).Save(Path.Combine(work, "content.opf"));

        var ncxRoot = new XElement(Ncx + "ncx", new XAttribute("version", "2005-1"),
            new XElement(Ncx + "head", new XElement(Ncx + "meta", new XAttribute("name", "dtb:uid"), new XAttribute("content", uid))),
            new XElement(Ncx + "docTitle", new XElement(Ncx + "text", title ?? "Libro")),
            new XElement(Ncx + "navMap", points));
        new XDocument(new XDeclaration("1.0", "utf-8", null), ncxRoot).Save(Path.Combine(work, "toc.ncx"));
        return Path.Combine(work, "content.opf");
    }

    static XElement NavPoint(string id, int order, string label, string src) =>
        new XElement(Ncx + "navPoint", new XAttribute("id", id), new XAttribute("playOrder", order),
            new XElement(Ncx + "navLabel", new XElement(Ncx + "text", label)), new XElement(Ncx + "content", new XAttribute("src", src)));

    // ---------- the process ----------

    static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    static async Task RunAsync(string converter, string arguments, CancellationToken ct, Action<string> progress)
    {
        var info = new ProcessStartInfo(converter, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using (var process = new Process { StartInfo = info })
        {
            var tail = new Queue<string>();
            void Line(string line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                lock (tail) { tail.Enqueue(line.Trim()); while (tail.Count > 6) tail.Dequeue(); }
                progress?.Invoke(line.Trim());
            }
            process.OutputDataReceived += (_, e) => Line(e.Data);
            process.ErrorDataReceived += (_, e) => Line(e.Data);
            try { process.Start(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                throw new InvalidOperationException("No se pudo ejecutar Calibre (" + converter + "): " + ex.Message);
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using (ct.Register(() => Kill(process)))
                await Task.Run(() => process.WaitForExit());
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                string[] lines; lock (tail) lines = tail.ToArray();
                throw new InvalidOperationException("Calibre no pudo convertirlo (código " + process.ExitCode + "): " + string.Join(" ", lines.Skip(Math.Max(0, lines.Length - 3))));
            }
        }
    }

    static void Kill(Process process)
    {
        try
        {
            // Calibre starts helper processes of its own; leaving them would keep converting after the cancel
            if (Path.DirectorySeparatorChar == '\\')
                Process.Start(new ProcessStartInfo("taskkill", "/PID " + process.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true })?.WaitForExit(5000);
            else
            {
                process.Kill(true);
            }
        }
        catch (Exception) { }
    }
}
