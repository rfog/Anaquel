using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Anaquel
{
    /// <summary>
    /// Button of the rail that starts Traductor, a separate program (cross-platform, own installer) that lives next to Anaquel: the button is
    /// enabled only when ..\Traductor\Traductor.exe exists (or its installer left a registered folder). Checked at start and whenever the window is activated.
    /// </summary>
    public partial class MainWindow
    {
        const string TranslatorExe = "Traductor.exe";
        // AppId of Traductor's installer (installer\Traductor.iss): the uninstall key it leaves says where it went
        const string TranslatorUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{5D2B7E41-8C3A-4E19-B6F0-2A9C14D8E573}_is1";

        string _translatorPath;

        void InitTranslatorButton()
        {
            TranslatorButton.Click += (_, __) => LaunchTranslator();
            Activated += (_, __) => RefreshTranslatorButton();
            RefreshTranslatorButton();
        }

        /// <summary>The Traductor next to Anaquel (..\Traductor), else the folder its installer registered; null when it is not installed.</summary>
        static string FindTranslator()
        {
            try
            {
                var sibling = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Traductor", TranslatorExe));
                if (File.Exists(sibling)) return sibling;

                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                    using (var key = hive.OpenSubKey(TranslatorUninstallKey))
                    {
                        var folder = key?.GetValue("InstallLocation") as string;
                        if (string.IsNullOrEmpty(folder)) continue;
                        var registered = Path.Combine(folder, TranslatorExe);
                        if (File.Exists(registered)) return registered;
                    }
            }
            catch (Exception ex) { App.Log("FindTranslator", ex); }
            return null;
        }

        void RefreshTranslatorButton()
        {
            _translatorPath = FindTranslator();
            TranslatorButton.IsEnabled = _translatorPath != null;
            TranslatorButton.ToolTip = _translatorPath != null
                ? "Traductor: traducir un ePub con modelos de lenguaje (programa independiente)"
                : "Traductor no está instalado junto a Anaquel (se busca en «..\\Traductor»). Instálalo con Traductor-<versión>-win-<arquitectura>-setup.exe";
        }

        void LaunchTranslator()
        {
            RefreshTranslatorButton();
            if (_translatorPath == null) { Status.Text = "Traductor no está instalado."; return; }
            try
            {
                Process.Start(new ProcessStartInfo(_translatorPath) { WorkingDirectory = Path.GetDirectoryName(_translatorPath), UseShellExecute = true });
                App.Info("Traductor lanzado: " + _translatorPath);
            }
            catch (Exception ex)
            {
                App.Log("LaunchTranslator", ex);
                Status.Text = "No se pudo abrir Traductor: " + ex.Message;
            }
        }
    }
}
