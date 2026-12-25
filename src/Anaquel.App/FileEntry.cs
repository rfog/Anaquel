using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>One row of the file list: a file or a folder, with the texts and the icon the list shows for it.</summary>
    internal sealed class FileEntry
    {
        public string Name { get; private set; }
        public string FullPath { get; private set; }
        public bool IsFolder { get; private set; }
        public DateTime Modified { get; private set; }
        public long Size { get; private set; }
        public string TypeText { get; private set; }
        public PackIconKind Icon { get; private set; }
        public Brush IconBrush { get; private set; }

        /// <summary>The name: what accessibility tools and type-to-find read for a row.</summary>
        public override string ToString() { return Name; }

        public string ModifiedText { get { return Modified == DateTime.MinValue ? "" : Modified.ToString("g", CultureInfo.CurrentCulture); } }
        public string SizeText { get { return IsFolder ? "" : FormatSize(Size); } }

        public static FileEntry From(FileSystemInfo info)
        {
            var folder = info is DirectoryInfo;
            var extension = folder ? "" : Path.GetExtension(info.Name).ToLowerInvariant();
            var kind = KindOf(folder, extension);
            DateTime modified;
            try { modified = info.LastWriteTime; } catch (Exception) { modified = DateTime.MinValue; }
            long size = 0;
            try { if (!folder) size = ((FileInfo)info).Length; } catch (Exception) { }
            return new FileEntry
            {
                Name = info.Name, FullPath = info.FullName, IsFolder = folder, Modified = modified, Size = size,
                TypeText = kind.Description(extension), Icon = kind.Icon, IconBrush = kind.Brush,
            };
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
            return (bytes / 1073741824.0).ToString("0.##", CultureInfo.CurrentCulture) + " GB";
        }

        // ---- icons: one generic folder, one per common kind of file, a plain sheet for the rest (no thumbnails) ----

        sealed class Kind
        {
            public PackIconKind Icon;
            public Brush Brush;
            public Func<string, string> Description;
        }

        static Brush Frozen(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }

        static readonly Kind FolderKind = new Kind { Icon = PackIconKind.Folder, Brush = Frozen(0xE0, 0xA0, 0x20), Description = e => "Carpeta de archivos" };
        static readonly Kind GenericKind = new Kind { Icon = PackIconKind.FileOutline, Brush = Frozen(0x80, 0x8A, 0x94), Description = e => e.Length > 1 ? "Fichero " + e.Substring(1).ToUpperInvariant() : "Fichero" };
        static readonly Dictionary<string, Kind> ByExtension = Build();

        static Dictionary<string, Kind> Build()
        {
            var map = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase);
            Action<string[], PackIconKind, Brush, string> add = (extensions, icon, brush, description) =>
            {
                var kind = new Kind { Icon = icon, Brush = brush, Description = e => description };
                foreach (var e in extensions) map[e] = kind;
            };
            add(new[] { ".pdf" }, PackIconKind.FilePdfBox, Frozen(0xD3, 0x2F, 0x2F), "Documento PDF");
            add(new[] { ".doc", ".docx", ".docm", ".dot", ".dotx", ".odt", ".rtf" }, PackIconKind.FileWordBox, Frozen(0x2B, 0x6C, 0xB0), "Documento de texto");
            add(new[] { ".xls", ".xlsx", ".xlsm", ".ods" }, PackIconKind.FileExcelBox, Frozen(0x21, 0x8A, 0x4A), "Hoja de cálculo");
            add(new[] { ".csv", ".tsv" }, PackIconKind.FileDelimited, Frozen(0x21, 0x8A, 0x4A), "Datos separados por comas");
            add(new[] { ".ppt", ".pptx", ".pptm", ".odp" }, PackIconKind.FilePowerpointBox, Frozen(0xD2, 0x69, 0x1E), "Presentación");
            add(new[] { ".txt", ".log" }, PackIconKind.FileDocumentOutline, Frozen(0x6B, 0x77, 0x82), "Documento de texto sin formato");
            add(new[] { ".md", ".markdown" }, PackIconKind.FileDocumentOutline, Frozen(0x6B, 0x77, 0x82), "Documento Markdown");
            add(new[] { ".html", ".htm", ".mhtml" }, PackIconKind.LanguageHtml5, Frozen(0xE4, 0x4D, 0x26), "Página web");
            add(new[] { ".xml", ".json", ".yaml", ".yml", ".cs", ".js", ".ts", ".py", ".css", ".sql", ".ps1", ".sh", ".bat" }, PackIconKind.CodeBraces, Frozen(0x6B, 0x77, 0x82), "Fichero de código o datos");
            add(new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".svg", ".heic", ".ico" }, PackIconKind.FileImage, Frozen(0x8E, 0x4C, 0xA8), "Imagen");
            add(new[] { ".mp3", ".m4a", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma", ".m4b", ".aiff", ".amr" }, PackIconKind.FileMusic, Frozen(0x17, 0x96, 0x8C), "Audio");
            add(new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v" }, PackIconKind.FileVideo, Frozen(0x3F, 0x6F, 0xD0), "Vídeo");
            add(new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz" }, PackIconKind.ZipBox, Frozen(0xB0, 0x8A, 0x1E), "Archivo comprimido");
            add(new[] { ".epub", ".mobi", ".azw3" }, PackIconKind.BookOpenPageVariant, Frozen(0x9A, 0x5B, 0x2E), "Libro electrónico");
            return map;
        }

        static Kind KindOf(bool folder, string extension)
        {
            if (folder) return FolderKind;
            Kind kind;
            return ByExtension.TryGetValue(extension, out kind) ? kind : GenericKind;
        }
    }
}
