using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Anaquel.Search.Extraction;

namespace Anaquel
{
    /// <summary>Configuración › Búsqueda: size limits of extraction and preview (0 = no limit) and extra text extensions.</summary>
    internal sealed partial class SettingsWindow
    {
        TextBox[] _limitBoxes;

        void InitLimitsTab()
        {
            var s = _config.Search;
            _limitBoxes = new[] { LimTextBox, LimXmlBox, LimEpubBox, LimZipEntryBox, LimZipTotalBox, LimZipCharsBox, LimHighlightBox, LimPreviewBox };
            var values = new[] { s.TextMb, s.XmlPartMb, s.EpubChapterMb, s.ZipEntryMb, s.ZipTotalMb, s.ZipCharsM, s.HighlightCharsM, s.PreviewCharsM };
            for (var i = 0; i < _limitBoxes.Length; i++) _limitBoxes[i].Text = values[i].ToString(CultureInfo.InvariantCulture);
            LimExtraBox.Text = s.ExtraTextExtensions ?? "";
            DownloadOnlineBox.IsChecked = _machine.DownloadOnlineFiles;
            NamesFirstBox.IsChecked = _machine.NamesFirst;
            SupportedTypesText.Text = string.Join("  ", ExtractorRegistry.CreateDefault().SupportedExtensions);
            LimResetButton.Click += (_, __) =>
            {
                var d = new SearchSettings();
                var defaults = new[] { d.TextMb, d.XmlPartMb, d.EpubChapterMb, d.ZipEntryMb, d.ZipTotalMb, d.ZipCharsM, d.HighlightCharsM, d.PreviewCharsM };
                for (var i = 0; i < _limitBoxes.Length; i++) _limitBoxes[i].Text = defaults[i].ToString(CultureInfo.InvariantCulture);
            };
        }

        /// <summary>Returns false (with a message) when a box is not a whole number of at least 0.</summary>
        bool TryReadLimits(out SearchSettings result)
        {
            result = new SearchSettings();
            var parsed = new long[_limitBoxes.Length];
            for (var i = 0; i < _limitBoxes.Length; i++)
            {
                if (!long.TryParse(_limitBoxes[i].Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out parsed[i]))
                {
                    MessageBox.Show(this, "Los límites son números enteros (0 = sin límite).", "Búsqueda");
                    Tabs.SelectedItem = SearchTab;
                    _limitBoxes[i].Focus();
                    return false;
                }
            }
            result.TextMb = parsed[0]; result.XmlPartMb = parsed[1]; result.EpubChapterMb = parsed[2]; result.ZipEntryMb = parsed[3];
            result.ZipTotalMb = parsed[4]; result.ZipCharsM = parsed[5]; result.HighlightCharsM = parsed[6]; result.PreviewCharsM = parsed[7];
            result.ExtraTextExtensions = LimExtraBox.Text.Trim();
            return true;
        }

        void CommitOnlineFiles()
        {
            _machine.DownloadOnlineFiles = DownloadOnlineBox.IsChecked == true;
            _machine.NamesFirst = NamesFirstBox.IsChecked == true;
        }

        /// <summary>Pushes the settings into the extraction library (called at startup and after saving).</summary>
        public static void ApplyLimits(SearchSettings s)
        {
            ExtractionLimits.TextMb = s.TextMb;
            ExtractionLimits.XmlPartMb = s.XmlPartMb;
            ExtractionLimits.EpubChapterMb = s.EpubChapterMb;
            ExtractionLimits.ZipEntryMb = s.ZipEntryMb;
            ExtractionLimits.ZipTotalMb = s.ZipTotalMb;
            ExtractionLimits.ZipCharsM = s.ZipCharsM;
            ExtractionLimits.HighlightCharsM = s.HighlightCharsM;
            ExtractionLimits.PreviewCharsM = s.PreviewCharsM;
            ExtractionLimits.ExtraTextExtensions = (s.ExtraTextExtensions ?? "")
                .Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.StartsWith(".") ? e : "." + e).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
