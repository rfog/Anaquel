using System;
using System.Text;
using System.Linq;
using System.Windows;

namespace Anaquel
{
    public partial class App : Application
    {
        SingleInstance _single;
        MainWindow _main;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // .NET has no Windows-1252 (old ANSI notes) unless the provider is registered
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => ThemeService.StyleTitleBar((Window)s)));
            if (e.Args.Length == 2 && e.Args[0] == "--export-icon") { AppIcon.ExportIco(e.Args[1]); Shutdown(); return; }
            if (e.Args.Length == 2 && e.Args[0] == "--export-web-icons") { AppIcon.ExportWebIcons(e.Args[1]); Shutdown(); return; }
            // Every window (derived classes included) takes the themed background, text color and font
            FrameworkElement.StyleProperty.OverrideMetadata(typeof(Window), new FrameworkPropertyMetadata(FindResource("AnaqueldowStyle")));
            DispatcherUnhandledException += (_, a) => { AppLog.Error("Excepción sin capturar en la interfaz", a.Exception); a.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (_, a) => AppLog.Error("Excepción sin capturar", a.ExceptionObject as Exception);

            var background = e.Args.Contains("--background");
            var quit = e.Args.Contains("--quit");
            var link = e.Args.FirstOrDefault(a => DocLinks.IsLink(a)); // anaquel://doc/<uuid>, from a link clicked anywhere

            _single = new SingleInstance();
            if (!_single.IsFirst)
            {
                _single.SignalRunning(quit, link); // the running instance shows itself, or exits for --quit
                Shutdown();
                return;
            }
            if (quit) { Shutdown(); return; } // nothing is running

            AppLog.Prune();
            AppLog.Info("Anaquel arranca (" + (background ? "en segundo plano" : "con ventana") + ", datos en " + Config.Dir + ", .NET " + Environment.Version + ")");

            // The window may be hidden for long periods, so the app only ends through ExitApp
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _single.Listen(
                onShow: () => Dispatcher.BeginInvoke(new Action(() => { _main?.ShowFromTray(); _main?.OpenPendingLink(); })),
                onQuit: () => Dispatcher.BeginInvoke(new Action(() => _main?.ExitApp(false))));

            _main = new MainWindow();
            MainWindow = _main;
            if (background) _main.StartHidden(); else _main.Show();
            DocLinks.RegisterProtocol();
            if (link != null) Dispatcher.BeginInvoke(new Action(() => { _main.ShowFromTray(); _main.OpenLink(link); }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppLog.Info("Anaquel termina");
            _single?.Dispose();
            base.OnExit(e);
        }

        // Older call sites keep these names; both now go to the single log
        internal static void Info(string message) => AppLog.Info(message);

        internal static void Log(string source, Exception ex) => AppLog.Error(source, ex);
    }
}
