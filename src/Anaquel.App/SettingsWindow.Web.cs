using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Anaquel.Remote;

namespace Anaquel
{
    /// <summary>Configuración › Web: the settings of the web interface (this computer only) and its password.</summary>
    internal sealed partial class SettingsWindow
    {
        void InitWebTab()
        {
            var w = _machine.Web;
            WebEnabledBox.IsChecked = w.Enabled;
            WebScopeBox.SelectedIndex = w.Lan ? 0 : 1;
            WebPortBox.Text = w.Port.ToString();
            WebDownloadsBox.IsChecked = w.AllowDownloads;
            WebUploadsBox.IsChecked = w.AllowUploads;
            WebMaxUploadBox.Text = w.MaxUploadMB.ToString();
            WebInboxBox.IsChecked = w.AllowInbox;
            ShowTokenState(false);
            WebHttpsBox.IsChecked = w.Https;
            WebHttpsNamesBox.Text = w.HttpsNames ?? "";
            WebHttpsState.Text = WebCertificates.Describe(_secretStore);
            WebHttpsHelp.Text = "Con HTTPS cada dispositivo (móvil, tableta, otro ordenador) tiene que instalar una vez el certificado de la autoridad que Anaquel crea. Guárdalo con el botón y llévalo al dispositivo, o abre desde el dispositivo https://NOMBRE:PUERTO/ca.cer (el navegador avisará la primera vez). Android: Ajustes › Seguridad › Cifrado y credenciales › Instalar un certificado › Certificado de CA. iPhone/iPad: abre el fichero, instala el perfil en Ajustes y actívalo en Ajustes › General › Información › Ajustes de certificados de confianza. Windows: doble clic › Instalar certificado › Entidades de certificación raíz de confianza. Después no hay que hacer nada más: Anaquel renueva solo el certificado del servidor antes de que caduque (dura " + WebCertificates.ServerDays + " días, lo máximo que aceptan el iPhone y el iPad) y cuando cambia la dirección del equipo o añades un nombre aquí. Solo «Crear certificado nuevo» obliga a instalarlo otra vez.";
            WebHttpsCreateButton.Click += (_, __) => CreateHttpsCertificate();
            WebHttpsExportButton.Click += (_, __) => ExportHttpsCertificate();
            WebTokenButton.Click += (_, __) =>
            {
                _pendingUploadToken = UploadToken.Create();
                WebTokenBox.Text = _pendingUploadToken;
                WebTokenBox.Visibility = Visibility.Visible;
                WebTokenCopyButton.IsEnabled = true;
                ShowTokenState(true);
            };
            WebTokenCopyButton.Click += (_, __) =>
            {
                try { Clipboard.SetText(_pendingUploadToken); WebTokenState.Text = "Clave copiada. Se activa al aceptar la configuración."; }
                catch (System.Runtime.InteropServices.ExternalException) { }
            };
            var address = "http://" + Environment.MachineName + ":" + w.Port;
            WebUploadHelp.Text = "Los clientes sin sesión (atajos del móvil, extensión) envían la clave en la cabecera «Authorization: Bearer …». Ficheros: POST " + address + "/api/upload?name=NOMBRE con el fichero como cuerpo. Notas y páginas: POST " + address + "/api/note con JSON {title, url, text, capture}. Los pasos para cada móvil están en el manual (F1).";

            foreach (var definition in new IndexService(_config).Definitions(_config))
                WebIndexList.Items.Add(new CheckBox { Content = definition.Name + "  (" + definition.BaseRoot + ")", Tag = definition.Name, Margin = new Thickness(0, 2, 0, 2), IsChecked = w.PublishedIndexes.Contains(definition.Name, StringComparer.OrdinalIgnoreCase) });

            WebPasswordState.Text = _secretStore.Has(WebSecrets.PasswordHash) ? "Ya hay una contraseña. Déjalo en blanco para conservarla." : "Todavía no hay contraseña: sin ella nadie puede entrar.";
        }

        string _pendingUploadToken;

        void CreateHttpsCertificate()
        {
            string problem;
            var extra = WebCertificates.ParseExtraNames(WebHttpsNamesBox.Text, out problem);
            if (extra == null) { MessageBox.Show(this, problem, "Web"); return; }

            if (WebCertificates.Exists(_secretStore) &&
                MessageBox.Show(this, (WebCertificates.IsLegacy(_secretStore) ? "El certificado actual es de una versión anterior y el iPhone y el iPad no lo aceptan. " : "Ya hay un certificado y se renueva solo; para añadir una dirección basta con escribirla en la lista y aceptar la configuración. ")
                    + "Si creas uno nuevo hay que instalar otra vez el certificado en todos los dispositivos (el anterior dejará de valer).\n\n¿Crear uno nuevo?",
                    "Web", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var names = WebCertificates.Create(_secretStore, extra);
                WebHttpsState.Text = WebCertificates.Describe(_secretStore);
                WebHttpsBox.IsChecked = true;
                MessageBox.Show(this, "Certificado creado para:\n" + string.Join("\n", names) + "\n\nGuarda el certificado con el botón de al lado e instálalo en tus dispositivos. El servidor lo usará al aceptar la configuración.", "Web");
            }
            catch (Exception ex)
            {
                AppLog.Error("Certificado web", ex);
                MessageBox.Show(this, "No se pudo crear el certificado: " + ex.Message, "Web");
            }
            finally { Mouse.OverrideCursor = null; }
        }

        void ExportHttpsCertificate()
        {
            if (!WebCertificates.Exists(_secretStore)) { MessageBox.Show(this, "Todavía no hay certificado: créalo primero.", "Web"); return; }
            var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Guardar el certificado de Anaquel", FileName = "Anaquel (autoridad local).cer", Filter = "Certificado (*.cer)|*.cer" };
            if (dialog.ShowDialog(this) != true) return;
            try { System.IO.File.Copy(WebCertificates.CaFile, dialog.FileName, true); WebHttpsState.Text = "Guardado en " + dialog.FileName + ". " + WebCertificates.Describe(_secretStore); }
            catch (Exception ex) { MessageBox.Show(this, "No se pudo guardar: " + ex.Message, "Web"); }
        }

        void ShowTokenState(bool created)
        {
            WebTokenState.Text = created
                ? "Clave nueva: cópiala ahora, no se vuelve a mostrar. Se activa al aceptar la configuración; la anterior dejará de valer."
                : _secretStore.Has(WebSecrets.UploadTokenHash) ? "Ya hay una clave de envío (no se puede volver a ver; crea otra si la pierdes)." : "Todavía no hay clave de envío: sin ella solo puede enviar quien haya entrado con la contraseña en la página web.";
        }

        bool ValidateWeb()
        {
            if (WebHttpsBox.IsChecked == true && !WebCertificates.Exists(_secretStore))
            {
                MessageBox.Show(this, "Para usar HTTPS hay que crear primero el certificado.", "Web");
                Tabs.SelectedItem = WebTab;
                return false;
            }
            int megabytes;
            if (!int.TryParse(WebMaxUploadBox.Text.Trim(), out megabytes) || megabytes < 1 || megabytes > 20000)
            {
                MessageBox.Show(this, "El tamaño máximo es un número de megabytes entre 1 y 20000.", "Web");
                Tabs.SelectedItem = WebTab;
                return false;
            }

            int port;
            if (!int.TryParse(WebPortBox.Text.Trim(), out port) || port < 1024 || port > 65535)
            {
                MessageBox.Show(this, "El puerto es un número entre 1024 y 65535.", "Web");
                Tabs.SelectedItem = WebTab;
                return false;
            }

            var password = WebPasswordBox.Password;
            if (password.Length > 0 || WebPassword2Box.Password.Length > 0)
            {
                if (password != WebPassword2Box.Password) { MessageBox.Show(this, "Las dos contraseñas no coinciden.", "Web"); Tabs.SelectedItem = WebTab; return false; }
                if (password.Length < 10) { MessageBox.Show(this, "La contraseña tiene que tener al menos 10 caracteres.", "Web"); Tabs.SelectedItem = WebTab; return false; }
            }
            else if (WebEnabledBox.IsChecked == true && !_secretStore.Has(WebSecrets.PasswordHash))
            {
                MessageBox.Show(this, "Pon una contraseña para activar la interfaz web.", "Web");
                Tabs.SelectedItem = WebTab;
                return false;
            }
            return true;
        }

        void CommitWeb()
        {
            var w = _machine.Web;
            w.Enabled = WebEnabledBox.IsChecked == true;
            w.Lan = WebScopeBox.SelectedIndex == 0;
            w.Port = int.Parse(WebPortBox.Text.Trim());
            w.AllowDownloads = WebDownloadsBox.IsChecked == true;
            w.Https = WebHttpsBox.IsChecked == true;
            w.HttpsNames = WebHttpsNamesBox.Text.Trim();
            w.AllowUploads = WebUploadsBox.IsChecked == true;
            w.MaxUploadMB = int.Parse(WebMaxUploadBox.Text.Trim());
            w.AllowInbox = WebInboxBox.IsChecked == true;
            if (_pendingUploadToken != null)
            {
                _secretStore.Set(WebSecrets.UploadTokenHash, UploadToken.Hash(_pendingUploadToken));
                _pendingUploadToken = null;
                AppLog.Info("Web: clave de envío nueva");
            }
            w.PublishedIndexes = WebIndexList.Items.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
            if (WebPasswordBox.Password.Length > 0)
            {
                _secretStore.Set(WebSecrets.PasswordHash, PasswordHasher.Hash(WebPasswordBox.Password));
                AppLog.Info("Web: contraseña cambiada");
            }
            AppLog.Info("Web: " + (w.Enabled ? "activada, puerto " + w.Port + (w.Lan ? ", red local" : ", solo este equipo") + (w.AllowUploads ? ", envío al Inbox permitido (máx. " + w.MaxUploadMB + " MB)" : "") + (w.AllowInbox ? ", ordenar el Inbox permitido" : "") : "desactivada") + ", índices: " + string.Join(", ", w.PublishedIndexes));
        }
    }
}