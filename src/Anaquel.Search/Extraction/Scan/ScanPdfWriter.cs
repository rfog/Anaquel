using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Anaquel.Search.Scan
{
    /// <summary>
    /// Writes MRC pages as a PDF with its own minimal writer (no PDF library): JPEG layers, the G4 stencil mask and an invisible text layer so the
    /// document can be searched and its text selected. The text uses the standard Helvetica font (nothing embedded) in WinAnsi, which covers Spanish,
    /// French and English; each word is stretched to the width of its box.
    /// </summary>
    public sealed class ScanPdfWriter
    {
        readonly List<byte[]> _objects = new List<byte[]>(); // object n is _objects[n - 1]; 1 = catalog, 2 = pages, 3 = font
        readonly List<int> _pages = new List<int>();

        public ScanPdfWriter() { _objects.Add(null); _objects.Add(null); _objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")); }

        public int PageCount { get { return _pages.Count; } }

        int Add(byte[] body) { _objects.Add(body); return _objects.Count; }

        static byte[] Stream(string dict, byte[] data)
        {
            var ms = new MemoryStream();
            var head = Encoding.ASCII.GetBytes("<< " + dict + " /Length " + data.Length + " >>\nstream\n");
            ms.Write(head, 0, head.Length); ms.Write(data, 0, data.Length);
            var tail = Encoding.ASCII.GetBytes("\nendstream");
            ms.Write(tail, 0, tail.Length);
            return ms.ToArray();
        }

        static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        /// <param name="words">May be null. Coordinates are in pixels of an image <paramref name="wordsImageWidth"/> pixels wide that covers the whole page.</param>
        public void AddPage(MrcPage page, IList<ScanWord> words, double wordsImageWidth)
        {
            var bg = Add(Stream("/Type /XObject /Subtype /Image /Width " + page.BackgroundWidth + " /Height " + page.BackgroundHeight + " /ColorSpace " + ColourSpace(page.Background) + " /BitsPerComponent 8 /Filter /DCTDecode", page.Background));
            var content = new MemoryStream();
            Ascii(content, "q " + F(page.WidthPt) + " 0 0 " + F(page.HeightPt) + " 0 0 cm /Bg Do Q\n");
            var xobjects = "/Bg " + bg + " 0 R";

            if (page.MaskG4 != null)
            {
                // Ink is black in the G4 data, and a stencil paints where the sample is 0 = black (the default /BlackIs1 false)
                var mask = Add(Stream("/Type /XObject /Subtype /Image /Width " + page.Width + " /Height " + page.Height + " /ImageMask true /BitsPerComponent 1 /Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns " + page.Width + " /Rows " + page.Height + " >>", page.MaskG4));
                var fg = Add(Stream("/Type /XObject /Subtype /Image /Width " + page.ForegroundWidth + " /Height " + page.ForegroundHeight + " /ColorSpace " + ColourSpace(page.Foreground) + " /BitsPerComponent 8 /Filter /DCTDecode /Mask " + mask + " 0 R", page.Foreground));
                Ascii(content, "q " + F(page.WidthPt) + " 0 0 " + F(page.HeightPt) + " 0 0 cm /Fg Do Q\n");
                xobjects += " /Fg " + fg + " 0 R";
            }

            if (words != null && words.Count > 0 && wordsImageWidth > 0) WriteText(content, words, page.WidthPt / wordsImageWidth, page.HeightPt);

            var packed = Zlib(content.ToArray());
            var contentObject = Add(Stream("/Filter /FlateDecode", packed));
            var pageObject = Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + F(page.WidthPt) + " " + F(page.HeightPt) + "] /Resources << /XObject << " + xobjects + " >> /Font << /F1 3 0 R >> >> /Contents " + contentObject + " 0 R >>"));
            _pages.Add(pageObject);
        }

        /// <summary>The colour space the JPEG really has (one component = grey, whatever the encoder was asked): the PDF must say the same or the picture breaks.</summary>
        static string ColourSpace(byte[] jpeg)
        {
            for (var i = 2; i + 9 < jpeg.Length;)
            {
                if (jpeg[i] != 0xFF) { i++; continue; }
                var marker = jpeg[i + 1];
                if (marker == 0xFF) { i++; continue; }
                if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC) // start of frame
                    return jpeg[i + 9] == 1 ? "/DeviceGray" : "/DeviceRGB";
                i += 2 + (jpeg[i + 2] << 8 | jpeg[i + 3]);
            }
            return "/DeviceRGB";
        }

        static void Ascii(Stream s, string text) { var b = Encoding.ASCII.GetBytes(text); s.Write(b, 0, b.Length); }

        // Helvetica advance widths (1/1000 em) for ASCII 32..126; accented letters share their base letter's width
        static readonly int[] Widths =
        {
            278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,
            556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
            1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,
            667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
            333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,
            556,556,333,500,278,556,500,722,500,500,500,334,260,334,584,
        };
        const string Base = "AAAAAAACEEEEIIIIDNOOOOO*OUUUUYPsaaaaaaaceeeeiiiidnooooo/ouuuuypy";

        static int Advance(char c)
        {
            if (c >= 32 && c <= 126) return Widths[c - 32];
            if (c >= 0xC0 && c <= 0xFF) { var b = Base[c - 0xC0]; return b >= 32 && b <= 126 ? Widths[b - 32] : 556; }
            return 556;
        }

        static int WinAnsi(char c)
        {
            if ((c >= 0x20 && c <= 0x7E) || (c >= 0xA0 && c <= 0xFF)) return c;
            switch (c)
            {
                case '€': return 0x80; case '‚': return 0x82; case 'ƒ': return 0x83; case '„': return 0x84; case '…': return 0x85;
                case '†': return 0x86; case '‡': return 0x87; case 'ˆ': return 0x88; case '‰': return 0x89; case 'Š': return 0x8A;
                case '‹': return 0x8B; case 'Œ': return 0x8C; case 'Ž': return 0x8E; case '‘': return 0x91; case '’': return 0x92;
                case '“': return 0x93; case '”': return 0x94; case '•': return 0x95; case '–': return 0x96; case '—': return 0x97;
                case '˜': return 0x98; case '™': return 0x99; case 'š': return 0x9A; case '›': return 0x9B; case 'œ': return 0x9C;
                case 'ž': return 0x9E; case 'Ÿ': return 0x9F;
                default: return -1;
            }
        }

        static void WriteText(MemoryStream content, IList<ScanWord> words, double pointsPerPixel, double pageHeight)
        {
            Ascii(content, "BT 3 Tr\n"); // render mode 3: invisible
            foreach (var word in words)
            {
                if (string.IsNullOrWhiteSpace(word.Text) || word.Width <= 0 || word.Height <= 0) continue;
                var bytes = new List<byte>(); var natural = 0;
                foreach (var ch in word.Text)
                {
                    var code = WinAnsi(ch);
                    if (code < 0) continue;
                    bytes.Add((byte)code); natural += Advance(ch);
                }
                if (bytes.Count == 0 || natural == 0) continue;

                var size = Math.Max(2.0, word.Height * pointsPerPixel * 0.85);
                var boxWidth = word.Width * pointsPerPixel;
                var scale = Math.Max(10.0, Math.Min(1000.0, boxWidth / (natural / 1000.0 * size) * 100.0));
                var x = word.X * pointsPerPixel;
                var baseline = pageHeight - (word.Y + word.Height * 0.78) * pointsPerPixel;

                Ascii(content, "/F1 " + F(size) + " Tf " + F(scale) + " Tz 1 0 0 1 " + F(x) + " " + F(baseline) + " Tm (");
                foreach (var b in bytes)
                {
                    if (b == '(' || b == ')' || b == '\\') content.WriteByte((byte)'\\');
                    content.WriteByte(b);
                }
                content.WriteByte((byte)' '); // the space keeps extractors from gluing words together
                Ascii(content, ") Tj\n");
            }
            Ascii(content, "ET\n");
        }

        static byte[] Zlib(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var deflate = new DeflateStream(ms, CompressionMode.Compress, true)) deflate.Write(data, 0, data.Length);
                uint a = 1, b = 0;
                foreach (var v in data) { a = (a + v) % 65521; b = (b + a) % 65521; }
                var adler = (b << 16) | a;
                ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16)); ms.WriteByte((byte)(adler >> 8)); ms.WriteByte((byte)adler);
                return ms.ToArray();
            }
        }

        public void Save(string path)
        {
            using (var f = File.Create(path)) Save(f);
        }

        public void Save(Stream f)
        {
            _objects[0] = Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>");
            var kids = new StringBuilder();
            foreach (var p in _pages) kids.Append(p).Append(" 0 R ");
            _objects[1] = Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [" + kids.ToString().TrimEnd() + "] /Count " + _pages.Count + " >>");

            var offsets = new List<long>();
            long position = 0;
            Action<byte[]> write = b => { f.Write(b, 0, b.Length); position += b.Length; };
            write(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x35, 0x0A, 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A });
            for (var i = 0; i < _objects.Count; i++)
            {
                offsets.Add(position);
                write(Encoding.ASCII.GetBytes((i + 1) + " 0 obj\n")); write(_objects[i]); write(Encoding.ASCII.GetBytes("\nendobj\n"));
            }
            var xref = position;
            var tail = new StringBuilder();
            tail.Append("xref\n0 " + (_objects.Count + 1) + "\n0000000000 65535 f \n");
            foreach (var o in offsets) tail.Append(o.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
            tail.Append("trailer\n<< /Size " + (_objects.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            write(Encoding.ASCII.GetBytes(tail.ToString()));
        }
    }
}
