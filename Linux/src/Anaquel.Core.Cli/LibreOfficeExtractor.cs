using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Anaquel.Search.Extraction;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// Old binary Office files (.doc, .xls, .ppt…): LibreOffice converts them headless to the Open XML twin, which the regular extractor then reads.
    /// Slow (a second or two per file) and one at a time, so it only runs on files that need it.
    /// </summary>
    internal sealed class LibreOfficeExtractor : ITextExtractor
    {
        static readonly object Gate = new object();
        static readonly Dictionary<string, string> Targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".doc"] = "docx", [".dot"] = "docx", [".xls"] = "xlsx", [".xlt"] = "xlsx", [".ppt"] = "pptx", [".pps"] = "pptx", [".pot"] = "pptx",
        };

        readonly Func<ExtractorRegistry> _registry;
        public LibreOfficeExtractor(Func<ExtractorRegistry> registry) { _registry = registry; }

        public IReadOnlyCollection<string> Extensions => Targets.Keys;

        public static string Soffice =>
            File.Exists("/usr/bin/soffice") ? "/usr/bin/soffice" : File.Exists("/usr/bin/libreoffice") ? "/usr/bin/libreoffice" : null;

        public string Extract(Stream stream, string fileName)
        {
            var soffice = Soffice;
            if (soffice == null) return "";
            var extension = Path.GetExtension(fileName);
            if (!Targets.TryGetValue(extension, out var target)) return "";

            var work = Path.Combine(Path.GetTempPath(), "anaquel-lo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                var input = Path.Combine(work, "in" + extension.ToLowerInvariant());
                using (var file = File.Create(input)) stream.CopyTo(file);

                lock (Gate)
                {
                    var profile = Path.Combine(Path.GetTempPath(), "anaquel-soffice-profile-" + Environment.UserName);
                    var start = new ProcessStartInfo(soffice) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                    foreach (var a in new[] { "-env:UserInstallation=file://" + profile, "--headless", "--norestore", "--convert-to", target, "--outdir", work, input }) start.ArgumentList.Add(a);
                    using var process = Process.Start(start);
                    process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(120_000)) { try { process.Kill(true); } catch (InvalidOperationException) { } return ""; }
                }

                var converted = Path.Combine(work, "in." + target);
                if (!File.Exists(converted) || !_registry().TryGet("." + target, out var reader)) return "";
                return reader.ExtractFile(converted);
            }
            finally { try { Directory.Delete(work, true); } catch (IOException) { } }
        }
    }

    internal static class LinuxExtractors
    {
        /// <summary>The shared extractors plus the LibreOffice one for the old binary Office formats (only when LibreOffice is installed).</summary>
        public static ExtractorRegistry Create()
        {
            ExtractorRegistry registry = null;
            var list = new List<ITextExtractor>
            {
                new PlainTextExtractor(), new PdfTextExtractor(), new HtmlTextExtractor(), new OpenXmlTextExtractor(), new OpenDocumentTextExtractor(),
                new EpubTextExtractor(), new RtfTextExtractor(), new ZipTextExtractor(() => registry),
            };
            if (LibreOfficeExtractor.Soffice != null) list.Add(new LibreOfficeExtractor(() => registry));
            registry = new ExtractorRegistry(list);
            return registry;
        }
    }
}
