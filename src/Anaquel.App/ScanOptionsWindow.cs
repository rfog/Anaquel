using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>
    /// Asked before turning a folder of scanned pages into one PDF: text weight and background quality, as two groups of radio buttons that start on
    /// the values of Configuración › OCR, so Enter alone accepts the usual. Escape or Cancelar gives up.
    /// </summary>
    internal sealed class ScanOptionsWindow : Window
    {
        static readonly string[] Thickness =
        {
            "Fino — más delgado que el impreso",
            "Normal — el del impreso",
            "Grueso — más oscuro, aguanta mejor un original débil",
        };

        static readonly string[] Background =
        {
            "Compacta — el archivo más pequeño",
            "Normal",
            "Fina — fondo y fotos más nítidos",
        };

        readonly RadioButton[] _thickness = new RadioButton[3];
        readonly RadioButton[] _background = new RadioButton[3];

        ScanOptionsWindow(string folderName, int imageCount, int thickness, int background)
        {
            Title = "OCR a PDF de la carpeta";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock
            {
                Text = "«" + folderName + "»: " + imageCount + " imágenes en un solo PDF con texto.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            });
            panel.Children.Add(Group("Grosor del texto", "thickness", Thickness, _thickness, thickness));
            panel.Children.Add(Group("Fondo y calidad de imagen", "background", Background, _background, background));

            var ok = new Button { Content = "Continuar", IsDefault = true, Padding = new Thickness(16, 3, 16, 3), Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(16, 3, 16, 3) };
            ok.Click += (_, __) => DialogResult = true;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;

            // Focus on the chosen thickness, so the arrow keys work at once and Enter accepts
            Loaded += (_, __) => _thickness[ClampIndex(thickness)].Focus();
        }

        static int ClampIndex(int index) => index < 0 ? 0 : index > 2 ? 2 : index;

        static GroupBox Group(string header, string name, string[] labels, RadioButton[] buttons, int selected)
        {
            var stack = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
            for (var i = 0; i < labels.Length; i++)
            {
                buttons[i] = new RadioButton { Content = labels[i], GroupName = name, IsChecked = i == ClampIndex(selected), Margin = new Thickness(0, 3, 0, 3) };
                stack.Children.Add(buttons[i]);
            }
            return new GroupBox { Header = header, Content = stack, Margin = new Thickness(0, 0, 0, 8) };
        }

        static int Chosen(RadioButton[] buttons)
        {
            for (var i = 0; i < buttons.Length; i++) if (buttons[i].IsChecked == true) return i;
            return 1;
        }

        /// <summary>Shows the dialog; null when cancelled, otherwise the thickness and background indexes (0, 1 or 2).</summary>
        public static (int Thickness, int Background)? Ask(Window owner, string folderName, int imageCount, int thickness, int background)
        {
            var window = new ScanOptionsWindow(folderName, imageCount, thickness, background) { Owner = owner };
            if (window.ShowDialog() != true) return null;
            return (Chosen(window._thickness), Chosen(window._background));
        }
    }
}
