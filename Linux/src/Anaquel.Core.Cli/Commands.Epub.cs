using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;
using Anaquel.Search;

namespace Anaquel.Core.Cli
{
    // «epub»: books and documents to ePub with Calibre's ebook-convert. One ePub per file, or with --single one ePub from all of them (the shell asks which
    // when the files are of the same type). The results go to the Inbox, like everything the program makes from a document.
    internal static partial class Commands
    {
        public static async Task<int> EpubAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Faltan los ficheros a convertir."); return 2; }
            var converter = CalibreConverter.Find(new[] { "/opt/calibre/ebook-convert" });
            if (converter == null) { Console.Error.WriteLine("Calibre no está instalado (hace falta su orden ebook-convert)."); return 2; }

            var files = o.Words.Select(Path.GetFullPath).ToList();
            var missing = files.Where(f => !File.Exists(f)).ToList();
            foreach (var m in missing) Console.Error.WriteLine(Path.GetFileName(m) + ": no existe");
            files = files.Except(missing).ToList();

            try
            {
                if (o.Has("single"))
                {
                    var parts = files.Where(CalibreConverter.CanMerge).ToList();
                    foreach (var f in files.Except(parts)) Console.Error.WriteLine(Path.GetFileName(f) + ": Calibre no convierte este tipo de fichero");
                    if (parts.Count < 2) { Console.Error.WriteLine("Hacen falta al menos dos ficheros que Calibre pueda convertir."); return 1; }

                    var title = o.Get("title") ?? CalibreConverter.MergedName(parts);
                    var target = o.Has("out") ? Path.GetFullPath(o.Get("out")) : UniquePath(Directory.CreateDirectory(env.InboxPath).FullName, FileNames.Sanitize(title, 100), ".epub");
                    var work = Path.Combine(env.DataDir, "temp");
                    Directory.CreateDirectory(work);
                    await CalibreConverter.MergeAsync(converter, parts, target, title, work, ct, Say);
                    Console.WriteLine("Guardado en el Inbox: " + target);
                    foreach (var part in parts) Relate(env, target, part, "epub");
                    return parts.Count == files.Count ? 0 : 1;
                }

                var failed = 0;
                foreach (var file in files)
                {
                    var name = Path.GetFileName(file);
                    if (string.Equals(Path.GetExtension(file), ".epub", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine(name + ": ya es un ePub"); continue; }
                    if (!CalibreConverter.CanConvert(file)) { Console.Error.WriteLine(name + ": Calibre no convierte este tipo de fichero"); failed++; continue; }
                    var target = o.Has("out") && files.Count == 1 ? Path.GetFullPath(o.Get("out"))
                        : UniquePath(Directory.CreateDirectory(env.InboxPath).FullName, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file), 100), ".epub");
                    try
                    {
                        await CalibreConverter.ConvertAsync(converter, file, target, o.Get("title"), ct, line => Say("«" + name + "»: " + line));
                        Console.WriteLine("Guardado en el Inbox: " + target);
                        Relate(env, target, file, "epub");
                    }
                    catch (InvalidOperationException ex) { Console.Error.WriteLine(name + ": " + ex.Message); failed++; }
                }
                return failed == 0 ? 0 : 1;
            }
            catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }
}
