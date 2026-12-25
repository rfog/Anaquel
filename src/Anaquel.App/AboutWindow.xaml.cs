using System;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>Acerca de: version, credits told with a straight face, and where this computer keeps its data.</summary>
    internal sealed partial class AboutWindow : Window
    {
        static readonly string[] Eggs =
        {
            "Has tocado el título. Anaquel lo agradece, pero sigue sin tener cosquillas.",
            "Otra vez. Claude tiene anotado cuántas veces; no dirá el número.",
            "A la tercera, un anaquel de verdad ya habría perdido un libro.",
            "Se rumorea que la séptima pulsación revela un secreto. Se rumorea mal.",
            "Dato real: en alguna parte de tu disco hay un índice que se sabe tus documentos mejor que tú.",
        };

        int _clicks;

        public AboutWindow()
        {
            InitializeComponent();
            MaxHeight = SystemParameters.WorkArea.Height - 20; // small screens (a Surface): the text scrolls instead of running off it
            VersionText.Text = "Versión " + AppVersion.Text + " · para Windows, por y para RFOG";
            DataText.Text = "Datos de este equipo: " + Config.Dir;
            TitleText.MouseLeftButtonUp += (_, __) =>
            {
                EggText.Text = Eggs[Math.Min(_clicks, Eggs.Length - 1)];
                EggText.Visibility = Visibility.Visible;
                _clicks++;
            };
            CloseButton.Click += (_, __) => Close();
        }
    }
}