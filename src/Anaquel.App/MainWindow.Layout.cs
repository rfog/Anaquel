using System;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>
    /// Horizontal layout (tree | list | preview) or vertical (tree | list above, preview below), for narrow screens. The button of the top bar toggles it;
    /// the choice and the sizes of the panes are kept in the configuration.
    /// </summary>
    public partial class MainWindow
    {
        bool _verticalLayout;

        void InitLayoutToggle()
        {
            LayoutButton.Click += (_, __) => { SetVerticalLayout(!_verticalLayout, false); };
        }

        /// <summary>Called once at start with the saved choice.</summary>
        void RestoreVerticalLayout()
        {
            if (_config.VerticalLayout) SetVerticalLayout(true, true);
            else UpdateLayoutButton();
        }

        void SetVerticalLayout(bool vertical, bool restoring)
        {
            if (!restoring && vertical == _verticalLayout) return;
            if (!restoring) RememberPaneSizes();
            _verticalLayout = vertical;
            _config.VerticalLayout = vertical;

            if (vertical)
            {
                ListCol.MinWidth = 250; ListCol.Width = new GridLength(1, GridUnitType.Star);
                SplitCol.Width = new GridLength(0);
                PreviewCol.MinWidth = 0; PreviewCol.Width = new GridLength(0);
                SideSplitter.Visibility = Visibility.Collapsed;
                TopSplitter.Visibility = Visibility.Visible;

                ListRow.MinHeight = 120; PreviewRow.MinHeight = 120;
                ListRow.Height = new GridLength(Math.Max(120, _config.ListHeight));
                SplitRow.Height = new GridLength(5);
                PreviewRow.Height = new GridLength(1, GridUnitType.Star);

                Place(ListPane, 0, 1); Grid.SetColumnSpan(ListPane, 3);
                Place(PreviewPane, 2, 1); Grid.SetColumn(PreviewPane, 2); Grid.SetColumnSpan(PreviewPane, 3);
            }
            else
            {
                ListRow.MinHeight = 0; PreviewRow.MinHeight = 0;
                ListRow.Height = new GridLength(1, GridUnitType.Star);
                SplitRow.Height = new GridLength(0);
                PreviewRow.Height = new GridLength(0);

                ListCol.Width = new GridLength(Math.Max(250, _config.ListWidth));
                SplitCol.Width = new GridLength(5);
                PreviewCol.MinWidth = 200; PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                SideSplitter.Visibility = Visibility.Visible;
                TopSplitter.Visibility = Visibility.Collapsed;

                Place(ListPane, 0, 3); Grid.SetColumn(ListPane, 2); Grid.SetColumnSpan(ListPane, 1);
                Place(PreviewPane, 0, 3); Grid.SetColumn(PreviewPane, 4); Grid.SetColumnSpan(PreviewPane, 1);
            }
            UpdateLayoutButton();
        }

        static void Place(FrameworkElement element, int row, int rowSpan)
        {
            Grid.SetRow(element, row);
            Grid.SetRowSpan(element, rowSpan);
        }

        void UpdateLayoutButton()
        {
            LayoutButton.ToolTip = _verticalLayout
                ? "Disposición horizontal: lista y vista previa una al lado de la otra"
                : "Disposición vertical: la lista arriba y la vista previa debajo (para pantallas estrechas)";
            if (LayoutButton.Content is PackIcon icon) icon.Kind = _verticalLayout ? PackIconKind.DockLeft : PackIconKind.DockBottom;
        }

        /// <summary>The size of the panes in the layout being left (the other layout keeps what it had).</summary>
        void RememberPaneSizes()
        {
            if (_verticalLayout) { if (ListRow.ActualHeight >= 120) _config.ListHeight = ListRow.ActualHeight; }
            else if (ListCol.ActualWidth >= 250) _config.ListWidth = ListCol.ActualWidth;
        }
    }
}
