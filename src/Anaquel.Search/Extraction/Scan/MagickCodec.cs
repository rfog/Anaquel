using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Anaquel.Search.Scan
{
    /// <summary>Upright pixels of a page image and the resolution they were scanned at.</summary>
    public sealed class ScanImage
    {
        public byte[] Rgb;
        public int Width, Height;
        public double Dpi;       // 0 = the file does not say
    }

    /// <summary>ImageMagick (`magick`) as image reader and JPEG encoder: what the Linux core uses, and the prototype tool.</summary>
    public sealed class MagickCodec : IScanCodec
    {
        readonly string _magick;

        public MagickCodec(string magick) { _magick = magick; }

        /// <summary>First frame of the file, EXIF orientation applied, turned clockwise by <paramref name="rotate"/> degrees and reduced to at most <paramref name="maxSide"/> pixels.</summary>
        public ScanImage Load(string path, int rotate, int maxSide)
        {
            var steps = new List<string> { path + "[0]", "-auto-orient" };
            if (rotate != 0) { steps.Add("-rotate"); steps.Add(rotate.ToString(CultureInfo.InvariantCulture)); }

            var info = new List<string>(steps); info.AddRange(new[] { "-format", "%w %h %x %U", "info:" });
            var parts = RunText(info).Split(' ');
            int w = int.Parse(parts[0], CultureInfo.InvariantCulture), h = int.Parse(parts[1], CultureInfo.InvariantCulture);
            double dpi = 0;
            double x;
            if (parts.Length > 2 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x))
                dpi = parts.Length > 3 && parts[3].IndexOf("Centimeter", StringComparison.OrdinalIgnoreCase) >= 0 ? x * 2.54 : x;

            var read = new List<string>(steps);
            read.AddRange(new[] { "-resize", maxSide + "x" + maxSide + ">", "-depth", "8", "-alpha", "remove", "-colorspace", "sRGB", "rgb:-" });
            var rgb = RunBytes(read);

            // A reduced image has fewer pixels for the same page: the resolution drops with it
            var longest = Math.Max(w, h);
            if (longest > maxSide) { var f = (double)maxSide / longest; w = (int)Math.Round(w * f); h = (int)Math.Round(h * f); dpi *= f; }
            if (rgb.Length < (long)w * h * 3) throw new InvalidOperationException("lectura incompleta de " + path);
            return new ScanImage { Rgb = rgb, Width = w, Height = h, Dpi = dpi };
        }

        public byte[] EncodeJpeg(byte[] rgb, int width, int height, bool gray, int quality)
        {
            var temp = Path.Combine(Path.GetTempPath(), "anaquel-mrc-" + Guid.NewGuid().ToString("N"));
            var ppm = temp + ".ppm"; var jpg = temp + ".jpg";
            try
            {
                using (var f = File.Create(ppm))
                {
                    var head = Encoding.ASCII.GetBytes("P6\n" + width + " " + height + "\n255\n");
                    f.Write(head, 0, head.Length); f.Write(rgb, 0, width * height * 3);
                }
                var args = new List<string> { ppm };
                if (gray) args.AddRange(new[] { "-colorspace", "Gray" });
                args.AddRange(new[] { "-quality", quality.ToString(CultureInfo.InvariantCulture), "-sampling-factor", "4:2:0", "-strip", jpg });
                RunText(args);
                return File.ReadAllBytes(jpg);
            }
            finally { try { File.Delete(ppm); File.Delete(jpg); } catch (IOException) { } }
        }

        static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        Process Start(IEnumerable<string> args)
        {
            var quoted = new List<string>();
            foreach (var a in args) quoted.Add(Quote(a));
            var info = new ProcessStartInfo(_magick, string.Join(" ", quoted)) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            return Process.Start(info);
        }

        string RunText(IEnumerable<string> args)
        {
            using (var p = Start(args))
            {
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new InvalidOperationException("magick terminó con " + p.ExitCode);
                return output.Trim();
            }
        }

        byte[] RunBytes(IEnumerable<string> args)
        {
            using (var p = Start(args))
            using (var ms = new MemoryStream())
            {
                p.StandardOutput.BaseStream.CopyTo(ms);
                p.WaitForExit();
                if (p.ExitCode != 0) throw new InvalidOperationException("magick terminó con " + p.ExitCode);
                return ms.ToArray();
            }
        }
    }
}
