using System;
using System.Collections.Generic;
using System.Globalization;

namespace Anaquel.Search.Scan
{
    public enum PageKind { Blank, Text, Mixed, Photo }

    /// <summary>A recognised word, in pixels of the image the recogniser saw (its width is given with the page, so that image may be smaller than the page picture).</summary>
    public sealed class ScanWord
    {
        public string Text;
        public double X, Y, Width, Height;
    }

    /// <summary>JPEG encoding, supplied by the platform (System.Drawing on Windows, ImageMagick on Linux).</summary>
    public interface IScanCodec
    {
        byte[] EncodeJpeg(byte[] rgb, int width, int height, bool gray, int quality);
    }

    /// <summary>Controls of the MRC page generation. The defaults are the «Normal» settings of Configuración › OCR.</summary>
    public sealed class MrcOptions
    {
        /// <summary>
        /// Where, between the darkest and the lightest pixel around a stroke, its edge is drawn: 0.5 follows the printed edge, lower is thinner text,
        /// higher is bolder. Decided stroke by stroke, so a faint stroke keeps the same weight as a dark one.
        /// </summary>
        public double InkWeight = 0.40;
        /// <summary>Local contrast (0–255) under which nothing counts as ink: paper grain and show-through stay out of the mask.</summary>
        public double MinContrast = 40;
        /// <summary>Drop ink blobs smaller than <see cref="SpeckArea"/>: dust and scanner noise.</summary>
        public bool RemoveSpecks = true;
        /// <summary>Smallest ink blob kept, in pixels at 300 dpi (it scales with the resolution). A full stop is about 12.</summary>
        public double SpeckArea = 6;

        /// <summary>Background resolution of a text page. Lower = smaller file and blurrier paper (the ink is never blurred: it lives in the mask).</summary>
        public double TextBackgroundDpi = 100;
        public int TextBackgroundQuality = 45;
        public double MixedBackgroundDpi = 150;
        public int MixedBackgroundQuality = 60;

        /// <param name="thickness">0 thin, 1 normal, 2 bold.</param>
        /// <param name="background">0 compact (smallest file), 1 normal, 2 fine (sharper paper and pictures).</param>
        public static MrcOptions From(int thickness, int background, bool removeSpecks)
        {
            var o = new MrcOptions { RemoveSpecks = removeSpecks };
            o.InkWeight = thickness <= 0 ? 0.30 : thickness == 1 ? 0.40 : 0.52;
            if (background <= 0) { o.TextBackgroundDpi = 72; o.TextBackgroundQuality = 35; o.MixedBackgroundDpi = 120; o.MixedBackgroundQuality = 50; }
            else if (background >= 2) { o.TextBackgroundDpi = 150; o.TextBackgroundQuality = 60; o.MixedBackgroundDpi = 200; o.MixedBackgroundQuality = 70; }
            return o;
        }
    }

    /// <summary>One page as layers: JPEG background, JPEG foreground (ink colour) with a CCITT G4 stencil mask, all ready to write.</summary>
    public sealed class MrcPage
    {
        public PageKind Kind;
        public int Width, Height;       // pixels of the full-resolution mask
        public double Dpi;
        public double WidthPt, HeightPt;
        public bool Gray;
        public byte[] Background; public int BackgroundWidth, BackgroundHeight;
        public byte[] Foreground; public int ForegroundWidth, ForegroundHeight;
        public byte[] MaskG4;           // null when the page has no mask
        public string Info;
    }

    /// <summary>
    /// Mixed raster content: a scanned page is split into the ink (a 1-bit mask at full resolution, which keeps text razor sharp and costs a few KB),
    /// the colour of that ink (a tiny image) and everything else (paper, photos, stamps) at low resolution with the ink painted out. Pages are classified
    /// first: text pages get the full treatment, pages that are mostly picture keep their pixels in the background layer and only the text areas get a mask,
    /// and pages with no ink at all are just a small background.
    /// The ink is found twice, on purpose. A generous pass (everything clearly darker than the paper, dilated) decides what is taken OUT of the background,
    /// so no halo or smudge of the lettering is left there as noise. A precise pass (each stroke thresholded half-way between its own darkest and lightest
    /// neighbours) decides what is drawn in the MASK, so the text keeps the weight it has on paper instead of coming out bold.
    /// </summary>
    public static class MrcBuilder
    {
        /// <param name="rgb">Upright pixels, 3 bytes each (R, G, B), row after row.</param>
        /// <param name="dpi">Scan resolution of those pixels; 0 or an unlikely value means «unknown»: the page is fitted on an A4 sheet.</param>
        public static MrcPage Build(byte[] rgb, int w, int h, double dpi, MrcOptions options, IScanCodec codec)
        {
            if (dpi < 100 || dpi > 1200) dpi = w <= h ? Math.Max(w / 8.27, h / 11.69) : Math.Max(w / 11.69, h / 8.27);
            var page = new MrcPage { Width = w, Height = h, Dpi = dpi, WidthPt = w * 72.0 / dpi, HeightPt = h * 72.0 / dpi };
            Analyse(rgb, w, h, dpi, options ?? new MrcOptions(), codec, page);
            return page;
        }

        static void Analyse(byte[] rgb, int w, int h, double dpi, MrcOptions options, IScanCodec codec, MrcPage page)
        {
            var n = w * h;
            var gray = new byte[n];
            long colourness = 0;
            for (int i = 0, j = 0; i < n; i++, j += 3)
            {
                int r = rgb[j], g = rgb[j + 1], b = rgb[j + 2];
                gray[i] = (byte)((299 * r + 587 * g + 114 * b) / 1000);
                colourness += Math.Abs(r - g) + Math.Abs(g - b);
            }

            // Paper level: the brightest big peak of the histogram. Ink level: the darkest 1 % of the page
            var hist = new int[256];
            foreach (var v in gray) hist[v]++;
            int paper = 255, best = 0;
            for (var v = 90; v < 256; v++)
            {
                var s = 0; for (var k = Math.Max(0, v - 3); k <= Math.Min(255, v + 3); k++) s += hist[k];
                if (s > best) { best = s; paper = v; }
            }
            int darkest = 0; { var seen = 0; for (var v = 0; v < 256; v++) { seen += hist[v]; if (seen >= n * 0.01) { darkest = v; break; } } }
            long pr = 0, pg = 0, pb = 0, pc = 0;
            for (int i = 0, j = 0; i < n; i++, j += 3)
                if (Math.Abs(gray[i] - paper) <= 6) { pr += rgb[j]; pg += rgb[j + 1]; pb += rgb[j + 2]; pc++; }
            double paperR = pc > 0 ? pr / (double)pc : paper, paperG = pc > 0 ? pg / (double)pc : paper, paperB = pc > 0 ? pb / (double)pc : paper;

            // Generous pass: clearly darker than its surroundings and than the paper, so paper grain and show-through never count
            var generous = GenerousInk(gray, w, h, dpi, paper);

            // Blocks that are not «paper with writing on it»: photographs, stamps, solid fills
            var block = Math.Max(8, (int)Math.Round(dpi / 20));
            int bw = (w + block - 1) / block, bh = (h + block - 1) / block;
            var photo = new bool[bw * bh];
            for (var by = 0; by < bh; by++)
                for (var bx = 0; bx < bw; bx++)
                {
                    int inkCount = 0, plain = 0, total = 0; long sr = 0, sg = 0, sb = 0;
                    for (var y = by * block; y < Math.Min(h, (by + 1) * block); y++)
                        for (var x = bx * block; x < Math.Min(w, (bx + 1) * block); x++)
                        {
                            var i = y * w + x; total++;
                            if (generous[i]) inkCount++;
                            else { plain++; sr += rgb[i * 3]; sg += rgb[i * 3 + 1]; sb += rgb[i * 3 + 2]; }
                        }
                    bool isPhoto;
                    if (plain == 0 || inkCount > total * 0.6) isPhoto = true;
                    else
                    {
                        var dr = sr / (double)plain - paperR; var dg = sg / (double)plain - paperG; var db = sb / (double)plain - paperB;
                        isPhoto = Math.Sqrt(dr * dr + dg * dg + db * db) > 55; // the grey halo of dense text already sits 30-40 away from the paper
                    }
                    photo[by * bw + bx] = isPhoto;
                }

            // A photograph or a stamp covers many neighbouring blocks; a lone «photo» block in a text page is just dense lettering
            var solid = new bool[photo.Length]; var photoCount = 0;
            for (var by = 0; by < bh; by++)
                for (var bx = 0; bx < bw; bx++)
                {
                    if (!photo[by * bw + bx]) continue;
                    var near = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int yy = by + dy, x2 = bx + dx;
                            if ((dy != 0 || dx != 0) && yy >= 0 && yy < bh && x2 >= 0 && x2 < bw && photo[yy * bw + x2]) near++;
                        }
                    if (near >= 4) { solid[by * bw + bx] = true; photoCount++; }
                }
            photo = solid;
            var photoShare = photoCount / (double)(bw * bh);
            long inkPixels = 0; foreach (var v in generous) if (v) inkPixels++;
            var inkShare = inkPixels / (double)n;

            page.Gray = colourness / (double)(n * 2) < 3.0 && Math.Abs(paperR - paperB) < 12;
            // Almost no ink: a blank page, a page with a stamp or a shadow from the scanner edge, a cover. Nothing for a mask to do
            if (inkShare < 0.003) page.Kind = photoShare > 0.5 ? PageKind.Photo : PageKind.Blank;
            else if (photoShare > 0.6) page.Kind = PageKind.Photo;
            else if (photoShare > 0.02) page.Kind = PageKind.Mixed;
            else page.Kind = PageKind.Text;

            // Photo zone (a block of margin around each photo block): no mask there, the background keeps the original pixels
            var zone = new bool[bw * bh];
            for (var by = 0; by < bh; by++)
                for (var bx = 0; bx < bw; bx++)
                    if (photo[by * bw + bx])
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int yy = by + dy, x2 = bx + dx;
                                if (yy >= 0 && yy < bh && x2 >= 0 && x2 < bw) zone[yy * bw + x2] = true;
                            }

            // On a text page the few «photo» blocks are bold lettering or a heading, not a picture: they belong to the mask like the rest
            if (page.Kind == PageKind.Text) zone = new bool[bw * bh];
            var useMask = page.Kind == PageKind.Text || page.Kind == PageKind.Mixed;
            bool[] ink = null;
            if (useMask)
            {
                // Precise pass: the mask
                ink = PreciseInk(gray, w, h, dpi, paper, darkest, options);
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                        if (zone[(y / block) * bw + x / block]) { ink[y * w + x] = false; }
                if (options.RemoveSpecks) RemoveSpecks(ink, gray, w, h, Math.Max(3, (int)Math.Round(options.SpeckArea * dpi * dpi / 90000.0)), (int)(darkest + 0.45 * (paper - darkest)));
            }
            long maskPixels = 0; if (ink != null) foreach (var v in ink) if (v) maskPixels++;
            page.Info = "paper=" + paper + " ink(generous)=" + (inkShare * 100).ToString("0.0", CultureInfo.InvariantCulture) + "% mask=" + (maskPixels * 100.0 / n).ToString("0.0", CultureInfo.InvariantCulture)
                + "% photoBlocks=" + (photoShare * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

            // What leaves the background: the generous ink and the mask, with a margin of 2 px (the anti-aliased halo of every stroke)
            bool[] removed = null;
            if (useMask)
            {
                var either = new bool[n];
                var lightInk = paper * 0.88; // ink bleed and smudges lighter than the generous pass catches: take them out of the background as well
                for (var i = 0; i < n; i++) either[i] = generous[i] || ink[i] || gray[i] < lightInk;
                var reach = Math.Max(2, (int)Math.Round(dpi / 130.0));
                removed = new bool[n];
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                    {
                        if (!either[y * w + x]) continue;
                        for (var dy = -reach; dy <= reach; dy++)
                            for (var dx = -reach; dx <= reach; dx++)
                            {
                                int yy = y + dy, x2 = x + dx;
                                if (yy >= 0 && yy < h && x2 >= 0 && x2 < w) removed[yy * w + x2] = true;
                            }
                    }
            }

            // Background: low resolution, ink and its halo filled in from the paper around
            double bgDpi; int bgQuality;
            switch (page.Kind)
            {
                case PageKind.Photo: bgDpi = Math.Min(dpi, 200); bgQuality = 60; break;
                case PageKind.Mixed: bgDpi = Math.Min(dpi, options.MixedBackgroundDpi); bgQuality = options.MixedBackgroundQuality; break;
                case PageKind.Blank: bgDpi = Math.Min(dpi, 100); bgQuality = 45; break;
                default: bgDpi = Math.Min(dpi, options.TextBackgroundDpi); bgQuality = options.TextBackgroundQuality; break;
            }
            var cell = Math.Max(1, (int)Math.Round(dpi / bgDpi));
            int bgW, bgH;
            var bg = Downsample(rgb, w, h, cell, i =>
            {
                if (!useMask || !removed[i]) return true;
                return zone[((i / w) / block) * bw + (i % w) / block]; // inside a photo zone nothing is removed
            }, new[] { paperR, paperG, paperB }, out bgW, out bgH);
            page.Background = codec.EncodeJpeg(bg, bgW, bgH, page.Gray, bgQuality); page.BackgroundWidth = bgW; page.BackgroundHeight = bgH;

            if (!useMask) return;

            // Foreground: the colour of the ink at 50 dpi. Only the darker half of the ink pixels sets it: the anti-aliased edge pixels are lighter, and
            // averaging them in made thin strokes come out pale and thick ones dark. A page with one ink colour gets a token 8x8 image.
            var fgCell = Math.Max(1, (int)Math.Round(dpi / 50));
            var inkGrays = new List<byte>();
            for (var i = 0; i < n; i += 5) if (ink[i]) inkGrays.Add(gray[i]);
            inkGrays.Sort();
            var core = inkGrays.Count > 0 ? inkGrays[inkGrays.Count / 2] : (byte)0;
            int fgW, fgH;
            var fg = Downsample(rgb, w, h, fgCell, i => ink[i] && gray[i] <= core, new double[] { 20, 20, 20 }, out fgW, out fgH);
            if (fgW * fgH > 64)
            {
                double mr = 0, mg = 0, mb = 0; var count = fgW * fgH;
                for (var i = 0; i < count; i++) { mr += fg[i * 3]; mg += fg[i * 3 + 1]; mb += fg[i * 3 + 2]; }
                mr /= count; mg /= count; mb /= count;
                double dev = 0; for (var i = 0; i < count; i++) dev += Math.Abs(fg[i * 3] - mr) + Math.Abs(fg[i * 3 + 1] - mg) + Math.Abs(fg[i * 3 + 2] - mb);
                if (dev / (count * 3) < 26) { fgW = fgH = 8; fg = new byte[8 * 8 * 3]; for (var i = 0; i < 64; i++) { fg[i * 3] = (byte)mr; fg[i * 3 + 1] = (byte)mg; fg[i * 3 + 2] = (byte)mb; } }
            }
            page.Foreground = codec.EncodeJpeg(fg, fgW, fgH, page.Gray, 50); page.ForegroundWidth = fgW; page.ForegroundHeight = fgH;

            // Mask: ink = 1 for the encoder (black)
            var stride = (w + 7) / 8;
            var mask = new byte[stride * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (ink[y * w + x]) mask[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            page.MaskG4 = G4Encoder.Encode(mask, w, h);
        }

        /// <summary>Everything clearly darker than the paper around it. Used to classify the page and to decide what is cleared out of the background.</summary>
        static bool[] GenerousInk(byte[] gray, int w, int h, double dpi, int paper)
        {
            var n = w * h;
            var radius = Math.Max(7, (int)Math.Round(dpi * 0.06));
            var integral = new long[(w + 1) * (h + 1)];
            for (var y = 0; y < h; y++)
            {
                long row = 0;
                for (var x = 0; x < w; x++) { row += gray[y * w + x]; integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + row; }
            }
            var ink = new bool[n];
            for (var y = 0; y < h; y++)
            {
                int y0 = Math.Max(0, y - radius), y1 = Math.Min(h, y + radius + 1);
                for (var x = 0; x < w; x++)
                {
                    int x0 = Math.Max(0, x - radius), x1 = Math.Min(w, x + radius + 1);
                    var sum = integral[y1 * (w + 1) + x1] - integral[y0 * (w + 1) + x1] - integral[y1 * (w + 1) + x0] + integral[y0 * (w + 1) + x0];
                    var mean = sum / (double)((x1 - x0) * (y1 - y0));
                    // In dense text the local mean is low, so a purely relative threshold misses the lighter strokes: never below 82 % of the paper
                    var threshold = Math.Min(paper - 18, Math.Max(mean * 0.92, paper * 0.82));
                    ink[y * w + x] = gray[y * w + x] < threshold;
                }
            }
            return ink;
        }

        /// <summary>
        /// The ink drawn in the mask: a pixel is ink when it is below the line between the darkest and the lightest pixel of its neighbourhood, placed at
        /// <see cref="MrcOptions.InkWeight"/> (local half-maximum thresholding). Neighbourhoods with little contrast are paper. The inside of very thick
        /// strokes has no local contrast either, so what is nearly as dark as the darkest ink of the page counts as ink by itself.
        /// </summary>
        static bool[] PreciseInk(byte[] gray, int w, int h, double dpi, int paper, int darkest, MrcOptions options)
        {
            var n = w * h;
            var r = Math.Max(2, (int)Math.Round(dpi * 0.017)); // a window about three strokes wide: it always sees both ink and paper
            byte[] mn, mx;
            LocalMinMax(gray, w, h, r, out mn, out mx);
            var solid = darkest + 0.28 * (paper - darkest);
            // Contrast needed to count as ink: a share of the page's own range (a faint print and a dark one need different floors), never under the configured minimum
            var minContrast = Math.Max(options.MinContrast, 0.38 * (paper - darkest));
            var ink = new bool[n];
            for (var i = 0; i < n; i++)
            {
                double lo = mn[i], hi = mx[i], contrast = hi - lo;
                if (contrast >= minContrast) ink[i] = gray[i] < lo + contrast * options.InkWeight;
                else ink[i] = gray[i] < solid && hi < paper - 25 && lo < solid + 20;
            }
            return ink;
        }

        /// <summary>Minimum and maximum of every (2r+1) x (2r+1) neighbourhood, as two passes of a 1-D window.</summary>
        static void LocalMinMax(byte[] gray, int w, int h, int r, out byte[] mn, out byte[] mx)
        {
            var n = w * h;
            var hmn = new byte[n]; var hmx = new byte[n];
            for (var y = 0; y < h; y++)
            {
                var row = y * w;
                for (var x = 0; x < w; x++)
                {
                    int x0 = Math.Max(0, x - r), x1 = Math.Min(w - 1, x + r);
                    byte lo = 255, hi = 0;
                    for (var k = x0; k <= x1; k++) { var v = gray[row + k]; if (v < lo) lo = v; if (v > hi) hi = v; }
                    hmn[row + x] = lo; hmx[row + x] = hi;
                }
            }
            mn = new byte[n]; mx = new byte[n];
            for (var y = 0; y < h; y++)
            {
                int y0 = Math.Max(0, y - r), y1 = Math.Min(h - 1, y + r);
                for (var x = 0; x < w; x++)
                {
                    byte lo = 255, hi = 0;
                    for (var k = y0; k <= y1; k++) { var i = k * w + x; if (hmn[i] < lo) lo = hmn[i]; if (hmx[i] > hi) hi = hmx[i]; }
                    mn[y * w + x] = lo; mx[y * w + x] = hi;
                }
            }
        }

        /// <summary>\n        /// Clears the specks: every 8-connected blob of ink smaller than <paramref name="minArea"/> pixels, and every blob under four times that whose darkest pixel is\n        /// still lighter than <paramref name="faint"/> (paper grain and dust are faint; a full stop or an accent has a dark core).\n        /// </summary>
        static void RemoveSpecks(bool[] ink, byte[] gray, int w, int h, int minArea, int faint)
        {
            var n = w * h;
            var seen = new bool[n];
            var stack = new int[Math.Min(n, 1 << 20)];
            var blob = new List<int>();
            for (var start = 0; start < n; start++)
            {
                if (!ink[start] || seen[start]) continue;
                blob.Clear();
                var area = 0; var darkestInBlob = 255;
                var top = 0; stack[top++] = start; seen[start] = true;
                while (top > 0)
                {
                    var i = stack[--top];
                    area++; if (gray[i] < darkestInBlob) darkestInBlob = gray[i];
                    if (blob.Count < minArea * 4) blob.Add(i); // only a small blob needs its pixels listed
                    int y = i / w, x = i - y * w;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int yy = y + dy, x2 = x + dx;
                            if (yy < 0 || yy >= h || x2 < 0 || x2 >= w) continue;
                            var j = yy * w + x2;
                            if (!ink[j] || seen[j]) continue;
                            seen[j] = true;
                            if (top == stack.Length) Array.Resize(ref stack, Math.Min(n, stack.Length * 2));
                            stack[top++] = j;
                        }
                }
                if (area < minArea || (area < minArea * 4 && darkestInBlob > faint)) foreach (var i in blob) ink[i] = false;
            }
        }

        /// <summary>Averages the pixels that pass <paramref name="valid"/> in every cell; cells with none take the average of their neighbours, then the fallback colour.</summary>
        static byte[] Downsample(byte[] rgb, int w, int h, int cell, Func<int, bool> valid, double[] fallback, out int outW, out int outH)
        {
            outW = (w + cell - 1) / cell; outH = (h + cell - 1) / cell;
            var sum = new long[outW * outH * 3]; var cnt = new int[outW * outH];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var i = y * w + x;
                    if (!valid(i)) continue;
                    var c = (y / cell) * outW + x / cell;
                    sum[c * 3] += rgb[i * 3]; sum[c * 3 + 1] += rgb[i * 3 + 1]; sum[c * 3 + 2] += rgb[i * 3 + 2]; cnt[c]++;
                }
            var value = new double[outW * outH * 3]; var has = new bool[outW * outH];
            for (var c = 0; c < cnt.Length; c++)
                if (cnt[c] > 0) { has[c] = true; for (var k = 0; k < 3; k++) value[c * 3 + k] = sum[c * 3 + k] / (double)cnt[c]; }
            for (var pass = 0; pass < 12; pass++)
            {
                var filled = new List<KeyValuePair<int, double[]>>();
                for (var y = 0; y < outH; y++)
                    for (var x = 0; x < outW; x++)
                    {
                        var c = y * outW + x;
                        if (has[c]) continue;
                        var acc = new double[3]; var m = 0;
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int yy = y + dy, x2 = x + dx;
                                if (yy < 0 || yy >= outH || x2 < 0 || x2 >= outW || !has[yy * outW + x2]) continue;
                                for (var k = 0; k < 3; k++) acc[k] += value[(yy * outW + x2) * 3 + k];
                                m++;
                            }
                        if (m > 0) filled.Add(new KeyValuePair<int, double[]>(c, new[] { acc[0] / m, acc[1] / m, acc[2] / m }));
                    }
                if (filled.Count == 0) break;
                foreach (var pair in filled) { has[pair.Key] = true; for (var k = 0; k < 3; k++) value[pair.Key * 3 + k] = pair.Value[k]; }
            }
            var result = new byte[outW * outH * 3];
            for (var c = 0; c < has.Length; c++)
                for (var k = 0; k < 3; k++) result[c * 3 + k] = (byte)Math.Max(0, Math.Min(255, Math.Round(has[c] ? value[c * 3 + k] : fallback[k])));
            return result;
        }
    }
}
