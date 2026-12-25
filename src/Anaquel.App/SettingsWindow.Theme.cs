using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Anaquel
{
    internal sealed partial class SettingsWindow
    {
        ThemeSettings _theme;
        bool _loadingTheme;

        void InitThemeTab()
        {
            _theme = new ThemeSettings
            {
                Base = _config.Theme.Base, Primary = _config.Theme.Primary, Secondary = _config.Theme.Secondary,
                Contrast = _config.Theme.Contrast, FontFamily = _config.Theme.FontFamily, FontSize = _config.Theme.FontSize,
            };

            foreach (var box in new[] { ThemePrimaryBox, ThemeSecondaryBox })
                foreach (var name in ThemeService.AccentNames) box.Items.Add(SwatchItem(name));

            foreach (var family in Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)) ThemeFontBox.Items.Add(family);
            foreach (var size in new[] { 10, 11, 12, 13, 14, 15, 16, 18, 20 }) ThemeSizeBox.Items.Add(size);

            ShowTheme();
            ThemeBaseBox.SelectionChanged += (_, __) => ThemeChanged();
            ThemePrimaryBox.SelectionChanged += (_, __) => ThemeChanged();
            ThemeSecondaryBox.SelectionChanged += (_, __) => ThemeChanged();
            ThemeContrastBox.SelectionChanged += (_, __) => ThemeChanged();
            ThemeFontBox.SelectionChanged += (_, __) => ThemeChanged();
            ThemeSizeBox.SelectionChanged += (_, __) => ThemeChanged();
            ThemeResetButton.Click += (_, __) => { _theme = new ThemeSettings(); ShowTheme(); ThemeService.Apply(_theme); };

            // Closing without Aceptar puts the saved look back
            Closed += (_, __) => { if (DialogResult != true) ThemeService.Apply(_config.Theme); };
        }

        static ComboBoxItem SwatchItem(string name)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            row.Children.Add(new Rectangle { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), Fill = new SolidColorBrush(ThemeService.Swatch(name)) });
            row.Children.Add(new TextBlock { Text = name });
            return new ComboBoxItem { Content = row, Tag = name };
        }

        static void Select(ComboBox box, string tag)
        {
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }

        void ShowTheme()
        {
            _loadingTheme = true;
            Select(ThemeBaseBox, _theme.Base);
            Select(ThemePrimaryBox, _theme.Primary);
            Select(ThemeSecondaryBox, _theme.Secondary);
            Select(ThemeContrastBox, _theme.Contrast);
            ThemeFontBox.SelectedItem = ThemeFontBox.Items.OfType<string>().FirstOrDefault(f => string.Equals(f, _theme.FontFamily, StringComparison.OrdinalIgnoreCase));
            ThemeSizeBox.SelectedItem = (int)Math.Round(_theme.FontSize);
            _loadingTheme = false;
        }

        void ThemeChanged()
        {
            if (_loadingTheme) return;
            string Tag(ComboBox box, string fallback) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;
            _theme.Base = Tag(ThemeBaseBox, _theme.Base);
            _theme.Primary = Tag(ThemePrimaryBox, _theme.Primary);
            _theme.Secondary = Tag(ThemeSecondaryBox, _theme.Secondary);
            _theme.Contrast = Tag(ThemeContrastBox, _theme.Contrast);
            if (ThemeFontBox.SelectedItem is string font) _theme.FontFamily = font;
            if (ThemeSizeBox.SelectedItem is int size) _theme.FontSize = size;
            ThemeService.Apply(_theme);
        }

        void CommitTheme() => _config.Theme = _theme;
    }
}
