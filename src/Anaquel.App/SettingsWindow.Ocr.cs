using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Anaquel
{
    /// <summary>Configuración › OCR: the active languages (at most three), automatic recognition while indexing, page limit, and how to install missing language packs.</summary>
    internal sealed partial class SettingsWindow
    {
        readonly List<CheckBox> _ocrBoxes = new List<CheckBox>();

        void InitOcrTab()
        {
            var o = _config.Ocr;
            OcrAutoBox.IsChecked = o.AutoOnIndex;
            OcrMaxPagesBox.Text = o.MaxPages.ToString();
            OcrThicknessBox.SelectedIndex = Math.Max(0, Math.Min(2, o.ScanThickness));
            OcrBackgroundBox.SelectedIndex = Math.Max(0, Math.Min(2, o.ScanBackground));
            OcrSpecksBox.IsChecked = o.ScanRemoveSpecks;
            BuildOcrLanguageRows(o.ActiveKeys());
        }

        /// <summary>A row per language the program offers: a box to make it active, whether Windows has its pack, and the command that installs it when it is missing.</summary>
        void BuildOcrLanguageRows(ICollection<string> active)
        {
            OcrLanguageList.Children.Clear();
            _ocrBoxes.Clear();
            var languages = OcrService.Languages();

            foreach (var language in languages.Where(l => l.Offered))
            {
                var box = new CheckBox { Content = language.Title, Tag = language.Key, IsChecked = active.Contains(language.Key), Width = 130, VerticalAlignment = VerticalAlignment.Center };
                box.Checked += (_, __) => LimitOcrActive(box);
                _ocrBoxes.Add(box);

                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                row.Children.Add(box);
                row.Children.Add(new TextBlock
                {
                    Text = language.Installed ? "✔ instalado" : "✘ no instalado",
                    Foreground = language.Installed ? Brushes.Gray : Brushes.IndianRed,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 100,
                });
                if (!language.Installed)
                {
                    var command = "Add-WindowsCapability -Online -Name \"" + language.Capability + "\"";
                    var copy = new Button { Content = "Copiar el comando de instalación", Padding = new Thickness(10, 2, 10, 2), ToolTip = "Pégalo en un PowerShell abierto como administrador:\r\n" + command };
                    copy.Click += (_, __) =>
                    {
                        try { Clipboard.SetText(command); copy.Content = "Copiado"; }
                        catch (Exception ex) { App.Log("OcrCopyCommand", ex); }
                    };
                    row.Children.Add(copy);
                }
                OcrLanguageList.Children.Add(row);
            }

            var others = languages.Where(l => !l.Offered).Select(l => l.Name).ToList();
            OcrStatusText.Text =
                "Un idioma activo que aún no está instalado también cuenta para el límite de tres. " +
                (others.Count > 0 ? "Otros idiomas que Windows ya tiene instalados (solo se usan a mano con «OCR en un idioma concreto»): " + string.Join(", ", others) + ". " : "") +
                "Para otro idioma, mira los paquetes disponibles con  Get-WindowsCapability -Online -Name \"Language.OCR*\"  y añade el que quieras con Add-WindowsCapability (PowerShell como administrador): aparecerá entre los instalados.";
        }

        /// <summary>Only <see cref="OcrSettings.MaxActive"/> languages may be active together.</summary>
        void LimitOcrActive(CheckBox changed)
        {
            if (_ocrBoxes.Count(b => b.IsChecked == true) <= OcrSettings.MaxActive) return;
            changed.IsChecked = false;
            MessageBox.Show(this, "Solo caben " + OcrSettings.MaxActive + " idiomas activos a la vez: cada uno añade una lectura más a cada documento y los parecidos se confunden.\n\nDesmarca otro antes, o usa «OCR en un idioma concreto» (botón derecho sobre el fichero) para un documento suelto.", "OCR");
        }

        bool ValidateOcr()
        {
            if (!_ocrBoxes.Any(b => b.IsChecked == true))
            {
                MessageBox.Show(this, "Marca al menos un idioma activo.", "OCR");
                Tabs.SelectedItem = OcrTab;
                return false;
            }
            if (int.TryParse(OcrMaxPagesBox.Text.Trim(), out var pages) && pages >= 0) return true;
            MessageBox.Show(this, "El máximo de páginas es un número entero (0 = todas).", "OCR");
            Tabs.SelectedItem = OcrTab;
            return false;
        }

        void CommitOcr()
        {
            var o = _config.Ocr;
            o.SetActive(_ocrBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag));
            o.AutoOnIndex = OcrAutoBox.IsChecked == true;
            o.MaxPages = int.Parse(OcrMaxPagesBox.Text.Trim());
            o.ScanThickness = Math.Max(0, OcrThicknessBox.SelectedIndex);
            o.ScanBackground = Math.Max(0, OcrBackgroundBox.SelectedIndex);
            o.ScanRemoveSpecks = OcrSpecksBox.IsChecked == true;
        }
    }
}
