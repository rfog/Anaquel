using System.ComponentModel;
using System.Globalization;
using System.Windows;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>One entry in the feed list: the entry itself plus what the user did with it in this session.</summary>
    internal sealed class FeedItem : INotifyPropertyChanged
    {
        bool _read;
        string _fullHtml;

        public FeedItem(FeedEntry entry, bool isRead)
        {
            Entry = entry;
            _read = isRead;
        }

        public FeedEntry Entry { get; }
        public event PropertyChangedEventHandler PropertyChanged;

        public bool IsRead
        {
            get => _read;
            set
            {
                if (_read == value) return;
                _read = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRead)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleWeight)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Opacity)));
            }
        }

        /// <summary>The page's own article when the feed only carried a summary and the user asked for the full text.</summary>
        public string FullHtml
        {
            get => _fullHtml;
            set
            {
                _fullHtml = value;
                Translation = null; // a translation belongs to the text it was made from
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FullHtml)));
            }
        }

        /// <summary>The entry translated to Spanish (same markup and images), or null while the original is shown.</summary>
        public FeedEntry Translation { get; set; }

        /// <summary>Detected original language and provider of the translation, for the status line.</summary>
        public string TranslationInfo { get; set; } = "";

        /// <summary>What is shown and printed: the translation when there is one, otherwise <see cref="Effective"/>.</summary>
        public FeedEntry ForRender => Translation ?? Effective;

        /// <summary>What is previewed and printed: the full article when it was downloaded, otherwise the feed's content.</summary>
        public FeedEntry Effective => _fullHtml == null ? Entry : Entry.WithContent(_fullHtml);

        // WPF uses this as the item's accessible name (screen readers, UI automation)
        public override string ToString() => Entry.Title;

        public string Title => Entry.Title;
        public FontWeight TitleWeight => _read ? FontWeights.Normal : FontWeights.SemiBold;
        public double Opacity => _read ? 0.6 : 1.0;

        public string Subtitle
        {
            get
            {
                var when = Entry.Published.HasValue ? Entry.Published.Value.ToLocalTime().ToString("d MMM yyyy", new CultureInfo("es-ES")) : "";
                return Entry.SourceName + (when.Length > 0 ? " · " + when : "") + (string.IsNullOrWhiteSpace(Entry.Author) ? "" : " · " + Entry.Author);
            }
        }
    }
}
