using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Anaquel
{
    /// <summary>Cheat sheet of the feed keys (the "?" button of the feed bar).</summary>
    internal sealed class FeedKeysHelpWindow : Window
    {
        static FeedKeysHelpWindow _open;

        static readonly string[][] Rows =
        {
            new[] { "J", "Entrada siguiente (con la opción de Configuración › Feeds, la que dejas se marca como leída)" },
            new[] { "K", "Entrada anterior" },
            new[] { "G  ·  Mayús+G", "Primera entrada  ·  última entrada" },
            new[] { "Espacio", "Bajar una página del artículo; al llegar al final, pasa a la siguiente entrada" },
            new[] { "W", "Descargar el artículo completo (otra pulsación vuelve al resumen del feed)" },
            new[] { "F", "Favorito: guarda una copia del artículo como HTML en el Inbox" },
            new[] { "P", "Guardar el PDF del artículo en el Inbox (lo marca como leído)" },
            new[] { "M", "Marcar como leída / no leída" },
            new[] { "Mayús+A", "Marcar como leído todo el feed abierto" },
            new[] { "O", "Abrir el artículo original en el navegador" },
            new[] { "S", "Resumir con IA" },
            new[] { "T", "Traducir al español (otra pulsación vuelve al original)" },
            new[] { "R", "Volver a descargar el feed" },
        };

        const string Notes =
            "Las teclas funcionan con el foco en la lista o dentro del artículo, sin Ctrl ni Alt, y no se activan mientras escribes en una caja de texto.\n" +
            "Las entradas salen de la más antigua a la más reciente (Configuración › Feeds lo permite cambiar).";

        public static void ShowSingle(Window owner)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new FeedKeysHelpWindow { Owner = owner };
            _open.Closed += (_, __) => _open = null;
            _open.Show();
        }

        FeedKeysHelpWindow()
        {
            Title = "Teclas de los feeds";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var grid = new Grid { Margin = new Thickness(16) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < Rows.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var key = new TextBlock { Text = Rows[i][0], FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 12, 4) };
                var meaning = new TextBlock { Text = Rows[i][1], Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(key, i);
                Grid.SetRow(meaning, i);
                Grid.SetColumn(meaning, 1);
                grid.Children.Add(key);
                grid.Children.Add(meaning);
            }

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "Teclas para leer feeds", FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 16, 16, 0) });
            panel.Children.Add(grid);
            panel.Children.Add(new TextBlock { Text = Notes, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 16, 16) });
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
            PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }
    }
}
