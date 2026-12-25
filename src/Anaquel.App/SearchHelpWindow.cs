using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Anaquel
{
    /// <summary>Quick reference of what can be typed in the search box (the Lucene classic query syntax).</summary>
    internal sealed class SearchHelpWindow : Window
    {
        static SearchHelpWindow _open;

        static readonly string[][] Rows =
        {
            new[] { "casa jardín", "Los dos términos a la vez (AND por defecto)" },
            new[] { "\"casa de campo\"", "La frase exacta" },
            new[] { "casa OR jardín", "Uno u otro" },
            new[] { "casa -jardín   ·   casa NOT jardín", "Excluir un término" },
            new[] { "+casa jardín", "Casa es obligatoria" },
            new[] { "(casa OR piso) AND jardín", "Agrupar con paréntesis" },
            new[] { "jard*   ·   *ardín", "Comodín de varias letras (también al principio)" },
            new[] { "ca?a", "Comodín de una letra" },
            new[] { "jardin~", "Palabras parecidas (tolera erratas)" },
            new[] { "\"casa jardín\"~5", "Las dos palabras a menos de 5 de distancia" },
            new[] { "casa^3 jardín", "Dar más peso a un término en el orden" },
            new[] { "name:factura", "Solo en el nombre del fichero (el nombre se trata como una palabra: name:factura.pdf)" },
            new[] { "content:factura", "Solo en el contenido" },
            new[] { "ext:pdf", "Solo ficheros de ese tipo (se puede combinar: contrato ext:pdf)" },
        };

        const string Notes =
            "AND, OR y NOT van en mayúsculas. Se ignoran mayúsculas y acentos (ano encuentra año) y no se reducen las palabras a su raíz.\n" +
            "Si la consulta está mal escrita (un paréntesis sin cerrar, por ejemplo) se busca tal cual, como texto.\n" +
            "Ruta, tamaño y fecha no se pueden buscar con la sintaxis.";

        public static void ShowSingle(Window owner)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new SearchHelpWindow { Owner = owner };
            _open.Closed += (_, __) => _open = null;
            _open.Show();
        }

        SearchHelpWindow()
        {
            Title = "Sintaxis de búsqueda";
            Width = 620;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var grid = new Grid { Margin = new Thickness(16) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < Rows.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var example = new TextBlock { Text = Rows[i][0], FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 4, 12, 4), TextWrapping = TextWrapping.Wrap };
                var meaning = new TextBlock { Text = Rows[i][1], Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(example, i);
                Grid.SetRow(meaning, i);
                Grid.SetColumn(meaning, 1);
                grid.Children.Add(example);
                grid.Children.Add(meaning);
            }

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "Qué se puede escribir en la caja de búsqueda", FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 16, 16, 0) });
            panel.Children.Add(grid);
            panel.Children.Add(new TextBlock { Text = Notes, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 16, 16) });
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
            PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }
    }
}
