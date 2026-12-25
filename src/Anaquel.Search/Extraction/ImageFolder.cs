using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Anaquel.Search.Extraction
{
    /// <summary>
    /// Decides whether a folder is a scanner dump (almost only page images) and in which order its pages go. Shared by the Windows app and the Linux core,
    /// so both turn the same folder into the same PDF.
    /// </summary>
    public static class ImageFolder
    {
        /// <summary>Formats every platform can read; each side may add its own (Linux also takes webp).</summary>
        public static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif" };

        /// <summary>Share of images (of the files that matter) from which a folder counts as «scanned pages».</summary>
        public const double MinimumShare = 0.9;

        static readonly string[] Noise = { "thumbs.db", "desktop.ini", ".ds_store" };

        public sealed class Analysis
        {
            public List<string> Images { get; } = new List<string>();
            public int Others { get; set; }
            public double Share => Images.Count + Others == 0 ? 0 : Images.Count / (double)(Images.Count + Others);
            public bool LooksScanned => Images.Count >= 2 && Share >= MinimumShare;
        }

        /// <summary>Images of the folder (not its subfolders) in natural name order. Hidden files, Thumbs.db and the like count neither way.</summary>
        public static Analysis Analyze(string folder, IEnumerable<string> extraExtensions = null)
        {
            var extensions = new HashSet<string>(Extensions.Concat(extraExtensions ?? Enumerable.Empty<string>()), StringComparer.OrdinalIgnoreCase);
            var result = new Analysis();
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(path);
                if (name.StartsWith(".", StringComparison.Ordinal) || name.StartsWith("~", StringComparison.Ordinal) || Noise.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                try { if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch (IOException) { continue; }
                if (extensions.Contains(Path.GetExtension(name))) result.Images.Add(path); else result.Others++;
            }
            result.Images.Sort((a, b) => NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
            return result;
        }

        const string Vowels = "aeiouáéíóúàèìòùâêîôûäëïöüAEIOUÁÉÍÓÚÀÈÌÒÙÂÊÎÔÛÄËÏÖÜ";

        /// <summary>
        /// Whether a recognised token has the shape of a word of a written language (letters only, a natural share of vowels). Text read in the wrong
        /// orientation gives mostly fragments that fail this, which is how a sideways page with a few lines is told apart from an upright one.
        /// </summary>
        public static bool LooksLikeWord(string token)
        {
            if (token == null || token.Length < 3) return false;
            var letters = token.Count(char.IsLetter);
            if (letters < 3 || letters < token.Length * 0.9) return false;
            var vowels = token.Count(c => Vowels.IndexOf(c) >= 0);
            var share = vowels / (double)letters;
            return share >= 0.25 && share <= 0.7;
        }

        /// <summary>«page2» before «page10», ignoring case; equal numbers with different leading zeros keep a stable order.</summary>
        public static int NaturalCompare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    var na = a.Substring(si, i - si).TrimStart('0');
                    var nb = b.Substring(sj, j - sj).TrimStart('0');
                    if (na.Length != nb.Length) return na.Length - nb.Length;
                    var c = string.CompareOrdinal(na, nb);
                    if (c != 0) return c;
                }
                else
                {
                    var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            var rest = (a.Length - i) - (b.Length - j);
            return rest != 0 ? rest : string.CompareOrdinal(a, b);
        }
    }
}
