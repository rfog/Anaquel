using System;
using System.IO;
using System.Windows;

namespace Anaquel
{
    /// <summary>The text recognised in one file, to read, correct, copy or keep as a text file.</summary>
    internal sealed partial class OcrResultWindow : Window
    {
        public OcrResultWindow(string file, OcrOutcome outcome, Func<string, string> save)
        {
            InitializeComponent();
            Title = "Texto reconocido — " + Path.GetFileName(file);
            InfoText.Text = Path.GetFileName(file) + " · " + outcome.Pages + " página(s) · idioma elegido: " + outcome.Language + ". Puedes corregir el texto antes de guardarlo.";
            TextBox.Text = outcome.Text;
            TextInset.KeepOffScrollBar(TextBox, 16);

            CopyButton.Click += (_, __) =>
            {
                try { Clipboard.SetText(TextBox.Text); ResultText.Text = "Copiado."; }
                catch (Exception ex) { ResultText.Text = ex.Message; }
            };
            SaveButton.Click += (_, __) =>
            {
                try { ResultText.Text = "Guardado: " + Path.GetFileName(save(TextBox.Text)); }
                catch (Exception ex) { ResultText.Text = "No se pudo guardar: " + ex.Message; }
            };
            CloseButton.Click += (_, __) => Close();
        }
    }
}
