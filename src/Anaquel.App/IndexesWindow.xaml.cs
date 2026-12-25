using System.ComponentModel;
using System.Windows;

namespace Anaquel
{
    internal sealed partial class IndexesWindow : Window
    {
        public IndexesWindow(Config config, IndexService service)
        {
            InitializeComponent();
            Panel.Initialize(config, service);
            CloseButton.Click += (_, __) => Close();
            Closing += OnClosing;
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (!Panel.IsRunning) return;
            // Closing is a pause, not a loss: the index is saved in batches, so what is done stays and the next update goes on from there
            Panel.RequestCancel();
            MessageBox.Show(this, "El indexado se pausa. Lo ya procesado queda guardado (y ya se puede buscar); la próxima actualización continúa donde se quedó.", "Índices", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
