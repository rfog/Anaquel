using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Anaquel.Search;
using UglyToad.PdfPig;

/// <summary>
/// Checks of PdfPages against files built here and read back with a different library (PdfPig), so what is verified is what any viewer will see:
/// rotation relative and persistent, extraction in document order with the same text and images, refusal of signed / protected / read-only /
/// damaged files, and that a refusal or a failure never touches the original nor leaves a temporary file behind.
/// An optional argument is a real PDF (for example a scan made by the app): its images must come out byte for byte the same.
/// </summary>
static class Program
{
    static int _failures, _checks;

    static void Check(bool ok, string what)
    {
        _checks++;
        if (!ok) { _failures++; Console.WriteLine("  FALLA: " + what); }
    }

    static void Throws(PdfPagesProblem problem, Action action, string what)
    {
        try { action(); Check(false, what + " (no falló)"); }
        catch (PdfPagesException ex) { Check(ex.Problem == problem, what + " (salió " + ex.Problem + ", se esperaba " + problem + ")"); }
    }

    static int Main(string[] args)
    {
        var dir = Path.Combine(Path.GetTempPath(), "anaquel-pdfpages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Console.WriteLine("PdfPages sobre " + (Type.GetType("Mono.Runtime") != null ? "Mono" : System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription));
            Ranges();
            Rotation(dir);
            OddTitles(dir);
            Extraction(dir);
            Refusals(dir);
            Atomicity(dir);
            if (args.Length > 0 && File.Exists(args[0])) RealFile(dir, args[0]);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        Console.WriteLine(_failures == 0 ? "OK: " + _checks + " comprobaciones" : _failures + " FALLO(S) de " + _checks);
        return _failures == 0 ? 0 : 1;
    }

    // ---- fixtures ----

    /// <summary>A valid PDF with N pages; page i says "Page i" and every page is a letter-size sheet.</summary>
    /// <param name="info">The document information dictionary, put in the trailer as /Info (e.g. one whose /Title is not text).</param>
    static string MakePdf(string path, int pages, string extraObject = null, string info = null)
    {
        var objects = new List<string>();
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objects.Add("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => (4 + i * 2) + " 0 R")) + "] /Count " + pages + " >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < pages; i++)
        {
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents " + (5 + i * 2) + " 0 R >>");
            var content = "BT /F1 24 Tf 72 700 Td (Page " + (i + 1) + ") Tj ET";
            objects.Add("<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream");
        }
        if (extraObject != null) objects.Add(extraObject);
        if (info != null) objects.Add(info);

        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++) { offsets.Add(sb.Length); sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("0000000000")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R").Append(info != null ? " /Info " + objects.Count + " 0 R" : "").Append(" >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()));
        return path;
    }

    static List<string> TextsOf(string path, string password = null)
    {
        using (var document = password == null ? PdfDocument.Open(path) : PdfDocument.Open(path, new ParsingOptions { Password = password }))
            return document.GetPages().Select(p => p.Text.Trim()).ToList();
    }

    static List<int> RotationsOf(string path, string password = null)
    {
        using (var document = password == null ? PdfDocument.Open(path) : PdfDocument.Open(path, new ParsingOptions { Password = password }))
            return document.GetPages().Select(p => p.Rotation.Value).ToList();
    }

    static bool NoTemporaries(string dir) { return !Directory.GetFiles(dir, "~*.tmp").Any(); }

    static string Hash(string path) { using (var sha = System.Security.Cryptography.SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path))); }

    // ---- checks ----

    static void Ranges()
    {
        Console.WriteLine("Intervalos");
        Check(string.Join(",", PdfPages.ParseRange("3-5, 9 ,1", 10)) == "1,3,4,5,9", "«3-5, 9 ,1» se ordena y expande");
        Check(string.Join(",", PdfPages.ParseRange("8-", 10)) == "8,9,10", "«8-» llega hasta el final");
        Check(string.Join(",", PdfPages.ParseRange("-3", 10)) == "1,2,3", "«-3» parte del principio");
        Check(string.Join(",", PdfPages.ParseRange("2;2,2-3", 10)) == "2,3", "sin repetidos y con «;»");
        Throws(PdfPagesProblem.NoSuchPage, () => PdfPages.ParseRange("11", 10), "página fuera del documento");
        Throws(PdfPagesProblem.NoSuchPage, () => PdfPages.ParseRange("5-3", 10), "intervalo al revés");
        Throws(PdfPagesProblem.NothingSelected, () => PdfPages.ParseRange(" , ", 10), "vacío");
        try { PdfPages.ParseRange("a-b", 10); Check(false, "texto no numérico"); } catch (FormatException) { Check(true, ""); }
        Check(PdfPages.DescribePages(new[] { 12, 3, 4, 5, 6, 7 }) == "3-7,12", "nombre corto «3-7,12»");
        Check(PdfPages.DescribePages(new[] { 1, 3, 5 }) == "1,3,5", "páginas sueltas");
    }

    /// <summary>
    /// A /Title in /Info that is not text (a name, a number, a list: invalid, but seen in the wild, and found when porting to the Mac) opens fine in
    /// Modify mode, but PDFsharp rewrites /Info when saving and fails there: turning such a file must still work.
    /// </summary>
    static void OddTitles(string dir)
    {
        Console.WriteLine("Título que no es texto");
        foreach (var (label, title) in new[] { ("nombre", "/NoEsTexto"), ("número", "42"), ("lista", "[(a) (b)]"), ("diccionario", "<< /A 1 >>") })
        {
            var file = MakePdf(Path.Combine(dir, "title-" + label + ".pdf"), 3, info: "<< /Title " + title + " /Producer (prueba) >>");
            try
            {
                PdfPages.Rotate(file, new[] { 2 }, 90);
                Check(string.Join(",", RotationsOf(file)) == "0,90,0", "título " + label + ": gira la página 2");
                Check(TextsOf(file).SequenceEqual(new[] { "Page 1", "Page 2", "Page 3" }), "título " + label + ": el texto sigue");
            }
            catch (Exception ex) { Check(false, "título " + label + ": girar lanzó " + ex.GetType().Name + ": " + ex.Message); }
            Check(NoTemporaries(dir), "título " + label + ": sin temporales");

            var copy = Path.Combine(dir, "title-" + label + " (copia).pdf");
            try
            {
                PdfPages.Rotate(file, new[] { 1 }, 180, output: copy);
                Check(string.Join(",", RotationsOf(copy)) == "180,90,0", "título " + label + ": copia girada");
            }
            catch (Exception ex) { Check(false, "título " + label + ": copia girada lanzó " + ex.GetType().Name + ": " + ex.Message); }
        }
    }

    static void Rotation(string dir)
    {
        Console.WriteLine("Rotación");
        var file = MakePdf(Path.Combine(dir, "rot.pdf"), 5);
        Check(RotationsOf(file).All(r => r == 0), "empieza sin girar");

        PdfPages.Rotate(file, new[] { 2, 4 }, 90);
        Check(string.Join(",", RotationsOf(file)) == "0,90,0,90,0", "gira solo las páginas pedidas");
        Check(TextsOf(file).SequenceEqual(new[] { "Page 1", "Page 2", "Page 3", "Page 4", "Page 5" }), "el texto sigue ahí tras girar");

        PdfPages.Rotate(file, new[] { 2 }, 90);
        PdfPages.Rotate(file, new[] { 4 }, -90);
        Check(string.Join(",", RotationsOf(file)) == "0,180,0,0,0", "el giro es relativo al actual (90+90 = 180, 90−90 = 0)");
        PdfPages.Rotate(file, new[] { 1 }, -90);
        Check(RotationsOf(file)[0] == 270, "−90 desde 0 da 270");
        PdfPages.Rotate(file, new[] { 1 }, 450);
        Check(RotationsOf(file)[0] == 0, "450 = 90: de 270 vuelve a 0");

        var before = Hash(file);
        PdfPages.Rotate(file, new[] { 3 }, 0);
        PdfPages.Rotate(file, new[] { 3 }, 360);
        Check(before == Hash(file), "girar 0° o 360° no reescribe el fichero");

        var copy = Path.Combine(dir, "rot-copy.pdf");
        PdfPages.Rotate(file, new[] { 5 }, 90, null, copy);
        Check(RotationsOf(copy)[4] == 90 && RotationsOf(file)[4] == 0, "con destino distinto, el original no cambia");
        Check(NoTemporaries(dir), "sin temporales");
    }

    static void Extraction(string dir)
    {
        Console.WriteLine("Extracción");
        var source = MakePdf(Path.Combine(dir, "ext.pdf"), 8);
        PdfPages.Rotate(source, new[] { 5 }, 90);
        var original = Hash(source);

        var output = Path.Combine(dir, "ext-out.pdf");
        var written = PdfPages.Extract(source, new[] { 7, 2, 5, 2 }, output);
        Check(written == 3, "devuelve las páginas escritas, sin repetir");
        Check(TextsOf(output).SequenceEqual(new[] { "Page 2", "Page 5", "Page 7" }), "en el orden del documento, no en el pedido");
        Check(string.Join(",", RotationsOf(output)) == "0,90,0", "cada página conserva su giro");
        Check(original == Hash(source), "el original no se toca");
        Throws(PdfPagesProblem.TargetExists, () => PdfPages.Extract(source, new[] { 1 }, output), "no pisa un fichero existente");
        Check(NoTemporaries(dir), "sin temporales");
    }

    static void Refusals(string dir)
    {
        Console.WriteLine("Firma, contraseña, permisos, páginas y ficheros dañados");

        var signed = MakePdf(Path.Combine(dir, "signed.pdf"), 3, "<< /Type /Sig /Filter /Adobe.PPKLite /ByteRange [0 100 200 300] /Contents <00> >>");
        var info = PdfPages.Inspect(signed);
        Check(info.Signed && info.PageCount == 3, "detecta la firma");
        var hash = Hash(signed);
        Throws(PdfPagesProblem.Signed, () => PdfPages.Rotate(signed, new[] { 1 }, 90), "no gira un PDF firmado en su sitio");
        Check(hash == Hash(signed), "el firmado queda intacto");
        PdfPages.Rotate(signed, new[] { 1 }, 90, null, Path.Combine(dir, "signed-copy.pdf"));
        Check(RotationsOf(Path.Combine(dir, "signed-copy.pdf"))[0] == 90, "sí se puede girar una copia");
        Check(PdfPages.Extract(signed, new[] { 1, 2 }, Path.Combine(dir, "signed-extract.pdf")) == 2, "extraer de uno firmado va a un fichero nuevo");
        Check(!PdfPages.Inspect(MakePdf(Path.Combine(dir, "plain.pdf"), 2)).Signed, "un PDF normal no sale firmado");

        // A /ByteRange split across the 1 MB read buffer must still be found
        var padded = MakePdf(Path.Combine(dir, "padded.pdf"), 2);
        using (var f = new FileStream(padded, FileMode.Append)) { var pad = new byte[(1 << 20) - 4]; for (var i = 0; i < pad.Length; i++) pad[i] = (byte)' '; f.Write(pad, 0, pad.Length); var tail = Encoding.ASCII.GetBytes("/ByteRange"); f.Write(tail, 0, tail.Length); }
        Check(PdfPages.Inspect(padded).Signed, "encuentra /ByteRange aunque quede partido entre dos lecturas");

        // Password protected: built by PDFsharp itself
        var secret = Path.Combine(dir, "secret.pdf");
        using (var source = PdfSharp.Pdf.IO.PdfReader.Open(MakePdf(Path.Combine(dir, "to-protect.pdf"), 3), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        using (var protectedDoc = new PdfSharp.Pdf.PdfDocument())
        {
            for (var i = 0; i < source.PageCount; i++) protectedDoc.AddPage(source.Pages[i]);
            protectedDoc.SecuritySettings.UserPassword = "clave";
            protectedDoc.SecuritySettings.OwnerPassword = "clave";
            protectedDoc.Save(secret);
        }
        Check(PdfPages.Inspect(secret).NeedsPassword, "detecta que pide contraseña");
        var secretHash = Hash(secret);
        Throws(PdfPagesProblem.PasswordRequired, () => PdfPages.Rotate(secret, new[] { 1 }, 90), "sin contraseña no gira");
        Throws(PdfPagesProblem.WrongPassword, () => PdfPages.Rotate(secret, new[] { 1 }, 90, "otra"), "con contraseña equivocada tampoco");
        Check(secretHash == Hash(secret), "el protegido queda intacto");
        PdfPages.Rotate(secret, new[] { 2 }, 90, "clave");
        Check(RotationsOf(secret, "clave")[1] == 90, "con su contraseña gira");
        var stillProtected = false;
        try { TextsOf(secret); } catch (Exception) { stillProtected = true; }
        Check(stillProtected, "y sigue protegido con la misma contraseña");
        var protectedOut = Path.Combine(dir, "secret-extract.pdf");
        Check(PdfPages.Extract(secret, new[] { 1, 3 }, protectedOut, "clave") == 2, "extrae de uno protegido con su contraseña");
        Check(TextsOf(protectedOut, "clave").SequenceEqual(new[] { "Page 1", "Page 3" }), "el extracto conserva el texto");
        stillProtected = false;
        try { TextsOf(protectedOut); } catch (Exception) { stillProtected = true; }
        Check(stillProtected, "y el extracto también pide la contraseña");

        var good = MakePdf(Path.Combine(dir, "good.pdf"), 3);
        Throws(PdfPagesProblem.NoSuchPage, () => PdfPages.Rotate(good, new[] { 4 }, 90), "página inexistente");
        Throws(PdfPagesProblem.NoSuchPage, () => PdfPages.Extract(good, new[] { 0 }, Path.Combine(dir, "x.pdf")), "la página 0 no existe");
        Throws(PdfPagesProblem.NothingSelected, () => PdfPages.Rotate(good, new int[0], 90), "sin páginas elegidas");
        Throws(PdfPagesProblem.NotFound, () => PdfPages.Rotate(Path.Combine(dir, "no-existe.pdf"), new[] { 1 }, 90), "fichero inexistente");

        var broken = Path.Combine(dir, "broken.pdf");
        File.WriteAllText(broken, "esto no es un PDF");
        Throws(PdfPagesProblem.Unreadable, () => PdfPages.Rotate(broken, new[] { 1 }, 90), "un fichero que no es PDF");
        Check(File.ReadAllText(broken) == "esto no es un PDF", "el dañado queda como estaba");

        var readOnly = MakePdf(Path.Combine(dir, "readonly.pdf"), 2);
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        try { Throws(PdfPagesProblem.ReadOnly, () => PdfPages.Rotate(readOnly, new[] { 1 }, 90), "solo lectura: se niega en su sitio"); }
        finally { File.SetAttributes(readOnly, FileAttributes.Normal); }
        Check(NoTemporaries(dir), "sin temporales");
    }

    static void Atomicity(string dir)
    {
        Console.WriteLine("Escritura atómica");
        var file = MakePdf(Path.Combine(dir, "atomic.pdf"), 3);
        var hash = Hash(file);

        // The target of an extract lives in a folder that does not exist: the write fails before anything is created
        try { PdfPages.Extract(file, new[] { 1 }, Path.Combine(dir, "no-such-folder", "out.pdf")); Check(false, "carpeta inexistente"); }
        catch (PdfPagesException ex) { Check(ex.Problem == PdfPagesProblem.WriteFailed || ex.Problem == PdfPagesProblem.ReadOnly, "carpeta de destino inexistente se avisa (" + ex.Problem + ")"); }
        Check(hash == Hash(file) && NoTemporaries(dir), "el original sigue igual y no queda temporal");

        // A file open elsewhere (a viewer that keeps it locked) can make the replace fail on Windows: the original must survive either way
        using (var lockFile = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { PdfPages.Rotate(file, new[] { 1 }, 90); }
            catch (PdfPagesException) { }
            catch (IOException) { }
        }
        Check(NoTemporaries(dir), "con el fichero bloqueado tampoco queda temporal");
        Check(RotationsOf(file).All(r => r == 0) || RotationsOf(file)[0] == 90, "el fichero sigue siendo un PDF válido");
    }

    /// <summary>A real file: images identical byte for byte after rotating and extracting (nothing recompressed), text and page count intact.</summary>
    static void RealFile(string dir, string real)
    {
        Console.WriteLine("Fichero real: " + Path.GetFileName(real));
        var copy = Path.Combine(dir, "real.pdf");
        File.Copy(real, copy);
        int count;
        using (var d = PdfDocument.Open(copy)) count = d.NumberOfPages;
        var pages = new[] { 1, Math.Min(3, count), count }.Distinct().ToArray();

        Func<string, int, List<string>> imageHashes = (path, number) =>
        {
            using (var d = PdfDocument.Open(path))
                return d.GetPage(number).GetImages().Select(i => { using (var sha = System.Security.Cryptography.SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(i.RawBytes.ToArray())); }).OrderBy(x => x).ToList();
        };
        var expected = pages.ToDictionary(p => p, p => imageHashes(copy, p));

        var extracted = Path.Combine(dir, "real-extract.pdf");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        PdfPages.Extract(copy, pages, extracted);
        Console.WriteLine("  extraer " + pages.Length + " páginas: " + sw.ElapsedMilliseconds + " ms, " + new FileInfo(extracted).Length / 1024 + " KB (original " + new FileInfo(copy).Length / 1024 + " KB)");
        for (var i = 0; i < pages.Length; i++)
            Check(imageHashes(extracted, i + 1).SequenceEqual(expected[pages[i]]), "imágenes idénticas en la página " + pages[i] + " del extracto");

        var textBefore = TextsOf(copy);
        sw.Restart();
        PdfPages.Rotate(copy, new[] { pages[0] }, 90);
        Console.WriteLine("  girar una página: " + sw.ElapsedMilliseconds + " ms");
        Check(TextsOf(copy).SequenceEqual(textBefore), "el texto de todas las páginas es el mismo tras girar");
        foreach (var p in pages) Check(imageHashes(copy, p).SequenceEqual(expected[p]), "imágenes idénticas en la página " + p + " tras girar");
        Check(RotationsOf(copy)[pages[0] - 1] % 360 != RotationsOf(real)[pages[0] - 1] % 360, "la página quedó girada");
    }
}
