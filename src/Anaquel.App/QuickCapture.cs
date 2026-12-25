using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace Anaquel
{
    /// <summary>
    /// Quick capture from any program: the selected text (or whatever is on the clipboard) becomes a Markdown note in the Inbox,
    /// an image on the clipboard becomes a PNG, and a screen region can be saved as a PNG.
    /// </summary>
    internal static class QuickCapture
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint Type; public KEYBDINPUT Ki; public long Padding; }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort Vk; public ushort Scan; public uint Flags; public uint Time; public IntPtr Extra; }

        const uint KeyUp = 2;
        const ushort VkControl = 0x11, VkShift = 0x10, VkMenu = 0x12, VkC = 0x43;

        public static string ForegroundTitle()
        {
            var text = new StringBuilder(256);
            GetWindowText(GetForegroundWindow(), text, text.Capacity);
            return text.ToString().Trim();
        }

        /// <summary>The shortcut that started the capture is still held down: sending Ctrl+C before it is released would arrive as Ctrl+Alt+C.</summary>
        static async Task WaitForModifiersReleasedAsync()
        {
            for (var i = 0; i < 40; i++)
            {
                if ((GetAsyncKeyState(VkControl) & 0x8000) == 0 && (GetAsyncKeyState(VkShift) & 0x8000) == 0 && (GetAsyncKeyState(VkMenu) & 0x8000) == 0) return;
                await Task.Delay(25);
            }
        }

        static void SendCopy()
        {
            INPUT Key(ushort vk, uint flags) => new INPUT { Type = 1, Ki = new KEYBDINPUT { Vk = vk, Flags = flags } };
            var inputs = new[] { Key(VkControl, 0), Key(VkC, 0), Key(VkC, KeyUp), Key(VkControl, KeyUp) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        /// <summary>
        /// Copies what is selected in the program in front (Ctrl+C) and reads the clipboard; when nothing was selected the clipboard keeps
        /// whatever it had, which is then what is captured. Returns the saved file, or null with the reason.
        /// </summary>
        public static async Task<(string Path, string Message)> CaptureAsync(Config config)
        {
            var origin = ForegroundTitle();
            await WaitForModifiersReleasedAsync();

            var before = GetClipboardSequenceNumber();
            SendCopy();
            for (var i = 0; i < 12 && GetClipboardSequenceNumber() == before; i++) await Task.Delay(40);
            await Task.Delay(40);

            string text = null;
            BitmapSource image = null;
            for (var attempt = 0; attempt < 6 && text == null && image == null; attempt++)
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsImage() && !System.Windows.Clipboard.ContainsText()) image = System.Windows.Clipboard.GetImage();
                    else if (System.Windows.Clipboard.ContainsText()) text = System.Windows.Clipboard.GetText();
                    else break;
                }
                catch (Exception) { await Task.Delay(60); } // another program holds the clipboard for a moment
            }

            if (image != null)
            {
                var png = UniqueInbox("Captura " + Stamp() + ".png");
                SavePng(image, png);
                return Finish(config, png);
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                var note = UniqueInbox("Nota " + Stamp() + " - " + TitleOf(text) + ".md");
                WriteAtomic(note, NoteText(text, origin));
                return Finish(config, note);
            }
            return (null, "No había nada seleccionado ni en el portapapeles.");
        }

        static (string, string) Finish(Config config, string path)
        {
            CacheMirror.Copy(config.CacheFolder, path, false);
            AppLog.Info("Captura rápida: " + path);
            return (path, "Guardado en el Inbox: " + Path.GetFileName(path));
        }

        static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");

        static string UniqueInbox(string name)
        {
            Directory.CreateDirectory(Config.InboxPath);
            return FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(name)), false);
        }

        /// <summary>First line of the text as a short name for the file.</summary>
        internal static string TitleOf(string text)
        {
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().TrimStart('#', '-', '*', ' ').Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("http://") || line.StartsWith("https://"))
                {
                    Uri uri;
                    if (Uri.TryCreate(line, UriKind.Absolute, out uri)) return uri.Host;
                }
                return line.Length > 50 ? line.Substring(0, 50).Trim() : line;
            }
            return "sin título";
        }

        internal static string NoteText(string text, string origin)
        {
            var sb = new StringBuilder("---\r\n");
            sb.Append("capturado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("\r\n");
            if (origin.Length > 0) sb.Append("origen: ").Append(origin.Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
            sb.Append("---\r\n\r\n").Append(text.Trim()).Append("\r\n");
            return sb.ToString();
        }

        static void SavePng(BitmapSource image, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var memory = new MemoryStream())
            {
                encoder.Save(memory);
                WriteAtomic(path, memory.ToArray());
            }
        }

        static void WriteAtomic(string target, string text) => WriteAtomic(target, new UTF8Encoding(false).GetBytes(text));

        /// <summary>Temp file in the data folder, then one rename: a sync client never sees a half-written note.</summary>
        static void WriteAtomic(string target, byte[] bytes)
        {
            var temp = Path.Combine(Config.Dir, "temp");
            Directory.CreateDirectory(temp);
            var staging = Path.Combine(temp, "~" + Guid.NewGuid().ToString("N") + Path.GetExtension(target));
            File.WriteAllBytes(staging, bytes);
            File.Move(staging, target);
        }

        // ---- Screen region ----

        /// <summary>Lets the user drag a rectangle over a frozen picture of the screen under the cursor and saves it as a PNG; null when cancelled.</summary>
        public static (string Path, string Message) CaptureScreenRegion(Config config)
        {
            var screen = Screen.FromPoint(Cursor.Position);
            using (var shot = new Bitmap(screen.Bounds.Width, screen.Bounds.Height))
            {
                using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(screen.Bounds.Location, Point.Empty, screen.Bounds.Size);
                Rectangle region;
                using (var overlay = new RegionOverlay(shot, screen.Bounds))
                {
                    overlay.ShowDialog();
                    region = overlay.Selection;
                }
                if (region.Width < 4 || region.Height < 4) return (null, "Captura cancelada.");

                using (var crop = shot.Clone(region, shot.PixelFormat))
                {
                    var png = UniqueInbox("Pantalla " + Stamp() + ".png");
                    using (var memory = new MemoryStream())
                    {
                        crop.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
                        WriteAtomic(png, memory.ToArray());
                    }
                    return Finish(config, png);
                }
            }
        }

        sealed class RegionOverlay : Form
        {
            readonly Bitmap _shot;
            Point _start;
            bool _dragging;

            public Rectangle Selection { get; private set; }

            public RegionOverlay(Bitmap shot, Rectangle bounds)
            {
                _shot = shot;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = bounds;
                TopMost = true;
                ShowInTaskbar = false;
                DoubleBuffered = true;
                Cursor = Cursors.Cross;
                KeyPreview = true;
                Shown += (_, __) => Activate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) { Selection = Rectangle.Empty; Close(); return; }
                _start = e.Location;
                _dragging = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!_dragging) return;
                Selection = Rectangle.FromLTRB(Math.Min(_start.X, e.X), Math.Min(_start.Y, e.Y), Math.Max(_start.X, e.X), Math.Max(_start.Y, e.Y));
                Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (!_dragging) return;
                _dragging = false;
                Close();
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { Selection = Rectangle.Empty; Close(); }
                else if (e.KeyCode == Keys.Enter) { Selection = new Rectangle(Point.Empty, _shot.Size); Close(); } // the whole screen
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.DrawImageUnscaled(_shot, 0, 0);
                using (var dim = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) e.Graphics.FillRectangle(dim, ClientRectangle);
                if (Selection.Width > 0 && Selection.Height > 0)
                {
                    e.Graphics.DrawImage(_shot, Selection, Selection, GraphicsUnit.Pixel);
                    using (var pen = new Pen(Color.FromArgb(255, 0, 150, 200), 2)) e.Graphics.DrawRectangle(pen, Selection);
                    var label = Selection.Width + " × " + Selection.Height;
                    e.Graphics.DrawString(label, Font, Brushes.White, Selection.X + 4, Math.Max(2, Selection.Y - 18));
                }
                else e.Graphics.DrawString("Arrastra para elegir la zona · Intro: toda la pantalla · Esc: cancelar", Font, Brushes.White, 12, 12);
            }
        }
    }
}
