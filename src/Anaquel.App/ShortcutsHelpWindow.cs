using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Anaquel
{
    /// <summary>Cheat sheet of every shortcut of the app (the keyboard button after «Ejecutar reglas»). The configurable ones show the current combination.</summary>
    internal sealed class ShortcutsHelpWindow : Window
    {
        static ShortcutsHelpWindow _open;

        public static void ShowSingle(Window owner, Config config)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new ShortcutsHelpWindow(config) { Owner = owner };
            _open.Closed += (_, __) => _open = null;
            _open.Show();
        }

        static string Show(KeyChord chord, string fallback) => chord != null && chord.IsValid ? chord.ToString() : fallback;

        ShortcutsHelpWindow(Config config)
        {
            var keys = config.ShortcutKeys;
            var sections = new List<KeyValuePair<string, string[][]>>
            {
                new KeyValuePair<string, string[][]>("En cualquier programa (Configuración › Atajos)", new[]
                {
                    new[] { Show(config.GlobalHotkey, "Ctrl+Alt+W"), "Mostrar u ocultar Anaquel" },
                    new[] { Show(config.CaptureHotkey, "Ctrl+Alt+N"), "Guardar el texto seleccionado (o el portapapeles) como nota en el Inbox; una imagen del portapapeles, como PNG" },
                    new[] { Show(config.ScreenshotHotkey, "Ctrl+Alt+P"), "Arrastrar una región de la pantalla y guardarla como PNG en el Inbox" },
                }),
                new KeyValuePair<string, string[][]>("Con Anaquel en primer plano", new[]
                {
                    new[] { Show(keys.Move, "Ctrl+Mayús+M"), "Mover la selección a otra carpeta" },
                    new[] { Show(keys.Copy, "Ctrl+Mayús+C"), "Copiar la selección a otra carpeta" },
                    new[] { Show(keys.Go, "Ctrl+Mayús+G"), "Ir a una carpeta" },
                    new[] { Show(keys.Undo, "Ctrl+Mayús+Z"), "Deshacer el último movimiento, copia o archivado" },
                    new[] { Show(keys.Quit, "Ctrl+Q"), "Salir de Anaquel del todo" },
                    new[] { "Ctrl+Mayús+I", "Ir al Inbox (no configurable)" },
                    new[] { "Ctrl+F", "Ir a la caja de búsqueda en los índices" },
                    new[] { "Ctrl+Mayús+F", "Buscar por nombre de fichero" },
                    new[] { "F3  ·  Mayús+F3", "Siguiente  ·  anterior coincidencia en la vista previa (con resultados de búsqueda)" },
                    new[] { "Ctrl+Alt+I", "Con texto seleccionado en la vista previa: poner ese texto como nombre del fichero seleccionado (conserva la extensión)" },
                    new[] { "Ctrl+S", "Guardar el texto que estás editando (desde cualquier sitio de la ventana)" },
                    new[] { "Esc", "Salir de los resultados de búsqueda y volver a la carpeta" },
                }),
                new KeyValuePair<string, string[][]>("Lista de ficheros", new[]
                {
                    new[] { "Intro  ·  doble clic", "Abrir el fichero con su programa; en una carpeta, entrar en ella" },
                    new[] { "Retroceso", "Subir a la carpeta superior" },
                    new[] { "Ctrl+C  ·  Ctrl+X  ·  Ctrl+V", "Copiar, cortar y pegar (compatible con el Explorador)" },
                    new[] { "Supr", "Enviar a la Papelera (también en el árbol de carpetas)" },
                    new[] { "F2", "Cambiar el nombre (la extensión queda fuera de la selección)" },
                    new[] { "F5", "Actualizar la lista" },
                    new[] { "Ctrl+A", "Seleccionar todo" },
                    new[] { "Escribir una letra", "Saltar al primer nombre que empiece así" },
                }),
                new KeyValuePair<string, string[][]>("Feeds (sin Ctrl ni Alt; no valen al escribir en una caja de texto)", new[]
                {
                    new[] { "J  ·  K", "Entrada siguiente  ·  anterior" },
                    new[] { "G  ·  Mayús+G", "Primera  ·  última entrada" },
                    new[] { "Espacio", "Bajar una página; al final, pasar a la siguiente" },
                    new[] { "W  ·  F  ·  P", "Artículo completo  ·  favorito (HTML en el Inbox)  ·  PDF en el Inbox" },
                    new[] { "M  ·  Mayús+A", "Marcar leída o no leída  ·  marcar todo el feed como leído" },
                    new[] { "O  ·  S  ·  T  ·  R", "Abrir el original  ·  resumir  ·  traducir  ·  volver a descargar el feed" },
                }),
            };

            Title = "Atajos de teclado";
            Width = 700;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 720;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(16) };
            foreach (var section in sections)
            {
                panel.Children.Add(new TextBlock { Text = section.Key, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < section.Value.Length; i++)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var key = new TextBlock { Text = section.Value[i][0], FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 12, 3), TextWrapping = TextWrapping.Wrap };
                    var meaning = new TextBlock { Text = section.Value[i][1], Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
                    Grid.SetRow(key, i);
                    Grid.SetRow(meaning, i);
                    Grid.SetColumn(meaning, 1);
                    grid.Children.Add(key);
                    grid.Children.Add(meaning);
                }
                panel.Children.Add(grid);
            }
            panel.Children.Add(new TextBlock { Text = "Las combinaciones configurables se cambian en Configuración › Atajos.", Foreground = Brushes.Gray, Margin = new Thickness(0, 12, 0, 0) });
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
            PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }
    }
}
