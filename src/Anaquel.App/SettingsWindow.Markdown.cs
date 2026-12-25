using System;
using System.Windows;

namespace Anaquel
{
    /// <summary>Configuración › Markdown: the style sheet of the rendered notes. The built-in one is shown (and used) until it is edited; saving it unchanged keeps the setting empty.</summary>
    internal sealed partial class SettingsWindow
    {
        static string Normalise(string css) => (css ?? "").Replace("\r\n", "\n").Trim();

        void InitMarkdownTab()
        {
            MarkdownCssBox.Text = string.IsNullOrWhiteSpace(_config.MarkdownCss) ? Anaquel.Feeds.MarkdownView.DefaultCss : _config.MarkdownCss;
            MarkdownCssBox.TextChanged += (_, __) => ShowMarkdownCssState();
            MarkdownCssResetButton.Click += (_, __) => MarkdownCssBox.Text = Anaquel.Feeds.MarkdownView.DefaultCss;
            ShowMarkdownCssState();
        }

        void ShowMarkdownCssState() =>
            MarkdownCssState.Text = Normalise(MarkdownCssBox.Text) == Normalise(Anaquel.Feeds.MarkdownView.DefaultCss) ? "el de serie" : "personalizado";

        void CommitMarkdown()
        {
            // null while it equals the built-in one: improvements to the default then reach the user by themselves
            _config.MarkdownCss = Normalise(MarkdownCssBox.Text) == Normalise(Anaquel.Feeds.MarkdownView.DefaultCss) || string.IsNullOrWhiteSpace(MarkdownCssBox.Text)
                ? null : MarkdownCssBox.Text.Replace("\r\n", "\n");
        }
    }
}
