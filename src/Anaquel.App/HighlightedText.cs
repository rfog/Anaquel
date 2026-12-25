using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Anaquel.Search.Searching;

namespace Anaquel
{
    /// <summary>TextBlock that renders the U+0001/U+0002 highlight markers of a search snippet as bold, tinted runs.</summary>
    internal sealed class HighlightedText : TextBlock
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source), typeof(string), typeof(HighlightedText), new PropertyMetadata("", (d, e) => ((HighlightedText)d).Rebuild((string)e.NewValue)));

        public string Source
        {
            get => (string)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        void Rebuild(string text)
        {
            Inlines.Clear();
            if (string.IsNullOrEmpty(text)) return;
            var inside = false;
            var start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                var atMarker = i < text.Length && (text[i] == SearchHit.HighlightStart || text[i] == SearchHit.HighlightEnd);
                if (i < text.Length && !atMarker) continue;
                if (i > start)
                {
                    var run = new System.Windows.Documents.Run(text.Substring(start, i - start));
                    if (inside) { run.FontWeight = FontWeights.Bold; run.Background = new SolidColorBrush(Color.FromRgb(255, 235, 130)); }
                    Inlines.Add(run);
                }
                if (i < text.Length) inside = text[i] == SearchHit.HighlightStart;
                start = i + 1;
            }
        }
    }
}
