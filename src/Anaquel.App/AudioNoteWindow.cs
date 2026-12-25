using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;

namespace Anaquel
{
    /// <summary>
    /// Small window that records the microphone to a 16 kHz mono WAV (small, plays everywhere and is what Whisper wants) while it is open.
    /// It shows a pulsing dot, the elapsed time and a level meter so it is obvious that sound is arriving. Closing it, or «Terminar y guardar»,
    /// stops and hands the file over; «Descartar» throws it away.
    /// </summary>
    internal sealed class AudioNoteWindow : Window
    {
        readonly WaveInEvent _wave;
        readonly WaveFileWriter _writer;
        readonly string _temp;
        readonly Action<string, TimeSpan, bool> _finished;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly DateTime _start = DateTime.UtcNow;
        readonly TextBlock _elapsed = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        readonly TextBlock _hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        readonly ProgressBar _level = new ProgressBar { Minimum = 0, Maximum = 1, Height = 10, Margin = new Thickness(0, 12, 0, 0) };
        readonly System.Windows.Shapes.Ellipse _dot = new System.Windows.Shapes.Ellipse { Width = 14, Height = 14, Fill = Brushes.Crimson, Margin = new Thickness(0, 0, 10, 0) };

        volatile float _peak;
        bool _everHeard;
        bool _stopping, _discard;

        /// <param name="finished">Called once, on the UI thread, when the file is complete: path of the temporary WAV, duration, and whether to throw it away.</param>
        public AudioNoteWindow(string tempPath, Action<string, TimeSpan, bool> finished)
        {
            _temp = tempPath;
            _finished = finished;

            Title = "Nota de audio";
            Width = 360;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true; // it stays above the window you are reading while you talk

            var header = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            header.Children.Add(_dot);
            header.Children.Add(new TextBlock { Text = "Grabando", FontSize = 16, VerticalAlignment = VerticalAlignment.Center });

            var save = new Button { Content = "Terminar y guardar", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 6, 0) };
            var discard = new Button { Content = "Descartar", Padding = new Thickness(14, 3, 14, 3) };
            save.Click += (_, __) => Close();
            discard.Click += (_, __) => { _discard = true; Close(); };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Children.Add(save);
            buttons.Children.Add(discard);

            _hint.Text = "Habla con normalidad. Al cerrar esta ventana, el audio se guarda en el Inbox.";
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(header);
            panel.Children.Add(_elapsed);
            panel.Children.Add(_level);
            panel.Children.Add(_hint);
            panel.Children.Add(buttons);
            Content = panel;

            // Opened last: if there is no microphone this throws and nothing is left half done
            _writer = new WaveFileWriter(tempPath, new WaveFormat(16000, 16, 1));
            _wave = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 100 };
            _wave.DataAvailable += OnData;
            _wave.RecordingStopped += OnRecordingStopped;
            try { _wave.StartRecording(); }
            catch { _writer.Dispose(); _wave.Dispose(); TryDelete(tempPath); throw; }

            _timer.Tick += OnTick;
            _timer.Start();
            Closing += (_, __) => StopRecording();
        }

        void OnData(object sender, WaveInEventArgs e)
        {
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
            var peak = 0;
            for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
            {
                var sample = Math.Abs((int)BitConverter.ToInt16(e.Buffer, i));
                if (sample > peak) peak = sample;
            }
            _peak = peak / 32768f;
        }

        void OnTick(object sender, EventArgs e)
        {
            var elapsed = DateTime.UtcNow - _start;
            _elapsed.Text = elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
            // Smoothed meter (a sqrt curve: speech peaks are small next to full scale)
            var shown = (float)Math.Sqrt(_peak);
            _level.Value = Math.Max(shown, _level.Value * 0.8);
            _dot.Opacity = (int)(elapsed.TotalSeconds * 2) % 2 == 0 ? 1 : 0.35;
            if (_peak > 0.002f) _everHeard = true;
            if (!_everHeard && elapsed.TotalSeconds > 3)
                _hint.Text = "No llega sonido. Comprueba el micrófono y el permiso de Windows (Configuración › Privacidad › Micrófono › «Permitir que las aplicaciones de escritorio accedan»).";
        }

        void StopRecording()
        {
            if (_stopping) return;
            _stopping = true;
            _timer.Stop();
            try { _wave.StopRecording(); }
            catch (Exception ex) { App.Log("AudioNote.Stop", ex); OnRecordingStopped(null, null); }
        }

        void OnRecordingStopped(object sender, StoppedEventArgs e)
        {
            var duration = DateTime.UtcNow - _start;
            try { _writer.Dispose(); } catch (Exception ex) { App.Log("AudioNote.Writer", ex); }
            try { _wave.Dispose(); } catch (Exception) { }
            if (e != null && e.Exception != null) App.Log("AudioNote.Recording", e.Exception);
            _finished(_temp, duration, _discard);
        }

        static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } }
    }
}
