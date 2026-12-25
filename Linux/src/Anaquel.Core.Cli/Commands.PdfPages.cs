using System;
using System.IO;
using System.Linq;
using Anaquel.Search;

namespace Anaquel.Core.Cli
{
    // Page operations on PDF files, the same code as the Windows app (Anaquel.Search/Extraction/PdfPages.cs): lossless, atomic, and they refuse what would damage the file
    internal static partial class Commands
    {
        /// <summary>Prints the outcome as one JSON object with --json (the shell reads it), as text otherwise; a refused operation exits with 2 and says why.</summary>
        static int PdfPagesResult(Options o, bool ok, string message, string output = null, int pages = 0, PdfPagesProblem? problem = null)
        {
            if (o.Has("json")) PrintJson(new { ok, message, output = output ?? "", pages, problem = problem?.ToString() ?? "" });
            else if (ok) Console.WriteLine(message);
            else Console.Error.WriteLine(message);
            return ok ? 0 : 2;
        }

        /// <summary>«pdf-info FICHERO»: page count, and whether it is signed, password-protected or read-only (those decide what can be done to it).</summary>
        public static int PdfInfo(Env env, Options o)
        {
            if (o.Words.Count == 0) return PdfPagesResult(o, false, "Falta el PDF.");
            try
            {
                var info = PdfPages.Inspect(Path.GetFullPath(o.Words[0]), o.Get("password"));
                var text = info.PageCount + " página(s)" + (info.Signed ? ", FIRMADO" : "") + (info.NeedsPassword ? ", pide contraseña" : "") + (info.ReadOnly ? ", solo lectura" : "");
                if (o.Has("json")) return PrintJson(new { ok = true, pages = info.PageCount, signed = info.Signed, needsPassword = info.NeedsPassword, readOnly = info.ReadOnly });
                Console.WriteLine(text);
                return 0;
            }
            catch (PdfPagesException ex) { return PdfPagesResult(o, false, ex.Message, problem: ex.Problem); }
        }

        /// <summary>
        /// «pdf-rotate FICHERO --pages 3,5-7 [--degrees 90|-90|180] [--out COPIA] [--password P]». Relative to the current turn; the file is replaced
        /// (atomically) unless --out names a copy. A signed or read-only file is refused in place.
        /// </summary>
        public static int PdfRotate(Env env, Options o)
        {
            if (o.Words.Count == 0 || !o.Has("pages")) return PdfPagesResult(o, false, "Uso: pdf-rotate FICHERO --pages 3,5-7 [--degrees 90|-90|180] [--out COPIA]");
            var path = Path.GetFullPath(o.Words[0]);
            var degrees = o.GetInt("degrees", 90);
            try
            {
                var info = PdfPages.Inspect(path, o.Get("password"));
                var pages = PdfPages.ParseRange(o.Get("pages"), info.PageCount);
                var output = o.Has("out") ? Path.GetFullPath(o.Get("out")) : null;
                if (output != null && File.Exists(output)) return PdfPagesResult(o, false, "Ya existe " + output + " (no se sobrescribe).", problem: PdfPagesProblem.TargetExists);
                PdfPages.Rotate(path, pages, degrees, o.Get("password"), output);
                return PdfPagesResult(o, true, pages.Count + " página(s) giradas " + degrees + "° en " + (output ?? path) + ".", output ?? path, pages.Count);
            }
            catch (PdfPagesException ex) { return PdfPagesResult(o, false, ex.Message, problem: ex.Problem); }
            catch (FormatException ex) { return PdfPagesResult(o, false, ex.Message, problem: PdfPagesProblem.NoSuchPage); }
            catch (ArgumentException ex) { return PdfPagesResult(o, false, ex.Message); }
        }

        /// <summary>
        /// «pdf-extract FICHERO --pages 3-7,12 [--out NUEVO] [--password P]»: the pages, as they are, in a new PDF; without --out it goes to the Inbox as
        /// «Nombre (p. 3-7,12).pdf». The source is not modified.
        /// </summary>
        public static int PdfExtract(Env env, Options o)
        {
            if (o.Words.Count == 0 || !o.Has("pages")) return PdfPagesResult(o, false, "Uso: pdf-extract FICHERO --pages 3-7,12 [--out NUEVO.pdf]");
            var path = Path.GetFullPath(o.Words[0]);
            try
            {
                var info = PdfPages.Inspect(path, o.Get("password"));
                var pages = PdfPages.ParseRange(o.Get("pages"), info.PageCount);
                string output;
                if (o.Has("out")) output = Path.GetFullPath(o.Get("out"));
                else
                {
                    Directory.CreateDirectory(env.InboxPath);
                    var stem = FileNames.Sanitize(Path.GetFileNameWithoutExtension(path)) + " (p. " + PdfPages.DescribePages(pages) + ")";
                    output = UniquePath(env.InboxPath, stem, ".pdf");
                }
                var written = PdfPages.Extract(path, pages, output, o.Get("password"));
                return PdfPagesResult(o, true, written + " página(s) extraídas a " + output + ".", output, written);
            }
            catch (PdfPagesException ex) { return PdfPagesResult(o, false, ex.Message, problem: ex.Problem); }
            catch (FormatException ex) { return PdfPagesResult(o, false, ex.Message, problem: PdfPagesProblem.NoSuchPage); }
        }
    }
}
