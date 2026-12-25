using System.Windows;

namespace Anaquel
{
    /// <summary>The document buttons of the toolbar (summarise, PDF, OCR, translate) act on files: inside the feeds they have nothing to act on, so they are off.</summary>
    public partial class MainWindow
    {
        void UpdateDocButtons()
        {
            var inFeeds = FeedPanel.Visibility == Visibility.Visible || InDevonthink; // DEVONthink's records are not files here either
            DocSummaryButton.IsEnabled = DocPdfButton.IsEnabled = OcrButton.IsEnabled = OcrPdfButton.IsEnabled = TranslateDocButton.IsEnabled = PdfPagesButton.IsEnabled = !inFeeds;
        }
    }
}