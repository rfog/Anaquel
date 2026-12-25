using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>Configuración › DEVONthink: which Mac, its token (in the SecretStore), and which databases the tree shows. Per computer.</summary>
    internal sealed partial class SettingsWindow
    {
        readonly SecretStore _devonthinkSecrets = new SecretStore();
        List<DevonthinkDatabase> _dtDatabases;
        bool _dtClearToken;

        void InitDevonthinkTab()
        {
            var settings = _config.Devonthink;
            DtEnabledBox.IsChecked = settings.Enabled;
            DtHostBox.Text = settings.Host ?? "";
            DtPortBox.Text = settings.Port.ToString();
            DtMaxBox.Text = settings.MaxResults.ToString();
            // Copies: the checkboxes edit these, and only «Aceptar» puts them in the configuration
            _dtDatabases = settings.Databases.Select(d => new DevonthinkDatabase { Name = d.Name, Uuid = d.Uuid, RootUuid = d.RootUuid, Show = d.Show }).ToList();
            DtDatabaseList.ItemsSource = _dtDatabases;
            ShowDtTokenState();
            DtClearTokenButton.Click += (_, __) => { _dtClearToken = true; DtTokenBox.Clear(); ShowDtTokenState(); };
            DtTokenBox.PasswordChanged += (_, __) => { if (DtTokenBox.Password.Length > 0) _dtClearToken = false; ShowDtTokenState(); };
            DtTestButton.Click += async (_, __) => await TestDevonthinkAsync();
        }

        void ShowDtTokenState()
        {
            var stored = _devonthinkSecrets.Has(DevonthinkService.TokenSecret);
            DtTokenState.Text = DtTokenBox.Password.Length > 0 ? "Se guardará el token escrito."
                : _dtClearToken ? "El token guardado se quitará al aceptar."
                : stored ? "Hay un token guardado (cifrado en este equipo). Déjalo vacío para conservarlo."
                : "No hay token guardado.";
            DtClearTokenButton.IsEnabled = stored && !_dtClearToken;
        }

        /// <summary>The token to use now: the one typed, none if it is being removed, or the stored one.</summary>
        string DtToken() => DtTokenBox.Password.Length > 0 ? DtTokenBox.Password.Trim() : _dtClearToken ? null : _devonthinkSecrets.Get(DevonthinkService.TokenSecret);

        bool TryReadDtNumbers(out int port, out int max)
        {
            max = 0;
            if (!int.TryParse(DtPortBox.Text.Trim(), out port) || port < 1 || port > 65535) { DtStatus.Text = "El puerto debe ser un número entre 1 y 65535."; return false; }
            if (!int.TryParse(DtMaxBox.Text.Trim(), out max) || max < 1 || max > 1000) { DtStatus.Text = "El máximo de resultados debe estar entre 1 y 1000."; return false; }
            return true;
        }

        /// <summary>Connects with what the tab holds now and lists the databases (keeping which ones were hidden).</summary>
        async Task TestDevonthinkAsync()
        {
            if (!TryReadDtNumbers(out var port, out var max)) return;
            var probe = new DevonthinkSettings { Host = DtHostBox.Text.Trim(), Port = port, MaxResults = max };
            var token = DtToken();
            DtTestButton.IsEnabled = false;
            DtStatus.Text = "Conectando con " + probe.Host + ":" + port + "…";
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    var started = DateTime.UtcNow;
                    var databases = await Task.Run(() => DevonthinkService.ReadDatabasesAsync(probe, token, cts.Token));
                    foreach (var database in databases)
                        database.Show = _dtDatabases.FirstOrDefault(d => d.Uuid == database.Uuid)?.Show ?? true;
                    _dtDatabases = databases;
                    DtDatabaseList.ItemsSource = _dtDatabases;
                    DtStatus.Text = "Conectado (" + (int)(DateTime.UtcNow - started).TotalMilliseconds + " ms): " + databases.Count + " bases de datos abiertas.";
                    AppLog.Info("DEVONthink: conexión probada con " + probe.Host + ":" + port + ", " + databases.Count + " bases");
                }
            }
            catch (Exception ex)
            {
                DtStatus.Text = ex is OperationCanceledException ? "DEVONthink no respondió en 30 segundos." : ex.Message;
                AppLog.Warn("DEVONthink: prueba de conexión fallida: " + DtStatus.Text);
            }
            finally { DtTestButton.IsEnabled = true; }
        }

        void CommitDevonthink()
        {
            var settings = _config.Devonthink;
            settings.Enabled = DtEnabledBox.IsChecked == true;
            var host = DtHostBox.Text.Trim();
            // Another Mac has other databases: what was read from the old one is forgotten
            if (!string.Equals(host, settings.Host, StringComparison.OrdinalIgnoreCase) && !_dtDatabases.Any(d => settings.Databases.All(old => old.Uuid != d.Uuid)))
                _dtDatabases = new List<DevonthinkDatabase>();
            settings.Host = host;
            if (int.TryParse(DtPortBox.Text.Trim(), out var port) && port > 0 && port <= 65535) settings.Port = port;
            if (int.TryParse(DtMaxBox.Text.Trim(), out var max) && max > 0 && max <= 1000) settings.MaxResults = max;
            settings.Databases = _dtDatabases;
            try
            {
                if (DtTokenBox.Password.Length > 0) _devonthinkSecrets.Set(DevonthinkService.TokenSecret, DtTokenBox.Password.Trim());
                else if (_dtClearToken) _devonthinkSecrets.Set(DevonthinkService.TokenSecret, null);
            }
            catch (Exception ex) { App.Log("DEVONthink token", ex); MessageBox.Show(this, "No se pudo guardar el token: " + ex.Message, "DEVONthink"); }
        }
    }
}
