using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Anaquel
{
    /// <summary>
    /// A gap between the text of a long, scrolling TextBox and its scroll bar. The box's Padding goes around the scroll bar too
    /// (Material's template), so the right edge of the text touched the bar however large the padding was.
    /// </summary>
    internal static class TextInset
    {
        public static void KeepOffScrollBar(TextBox box, double gap)
        {
            box.Loaded += (_, __) =>
            {
                var presenter = Find<ScrollContentPresenter>(box);
                if (presenter == null) return;
                var p = box.Padding;
                presenter.Margin = new Thickness(p.Left, p.Top, p.Right + gap, p.Bottom);
            };
        }

        static T Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) return found;
                var deeper = Find<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }
    }
}
