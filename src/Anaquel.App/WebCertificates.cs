using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Anaquel
{
    /// <summary>
    /// HTTPS for the web interface without any outside service: Anaquel makes its own certificate authority (10 years) and a server certificate for the
    /// names and addresses of this computer signed by it. The devices install the authority's public certificate once (<see cref="CaFile"/>, also offered
    /// at /ca.cer). iOS, iPadOS and macOS refuse server certificates valid for more than 825 days even from a trusted authority, so the server one lasts
    /// <see cref="ServerDays"/> and is issued again by <see cref="RenewIfNeeded"/> before it ends or when this computer gets a new address; for that the
    /// authority's key is kept, like the server's, in the secret store (DPAPI, current Windows user). Until 1.24.4 that key was thrown away and the server
    /// certificate lasted 10 years: such a pair cannot be renewed and the Apple devices do not accept it (<see cref="IsLegacy"/>).
    /// </summary>
    internal static class WebCertificates
    {
        const string PfxSecret = "web-https-pfx";
        const string CaSecret = "web-https-ca";

        /// <summary>Under Apple's limit of 825 days, with some margin.</summary>
        public const int ServerDays = 820;
        const int CaYears = 10;
        /// <summary>The server certificate is issued again when it has fewer days than this left.</summary>
        const int RenewDaysBefore = 60;

        static string Folder => Path.Combine(Config.Dir, "web-https");

        /// <summary>The public certificate of the authority (DER, no key) that the devices install.</summary>
        public static string CaFile => Path.Combine(Folder, "anaquel-ca.cer");

        static string NamesFile => Path.Combine(Folder, "names.txt");

        /// <summary>The name of this computer, "localhost" and every IPv4 address it has now.</summary>
        public static List<string> DefaultNames()
        {
            var names = new List<string> { Environment.MachineName, "localhost", "127.0.0.1" };
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        var text = address.Address.ToString();
                        if (!text.StartsWith("169.254.")) names.Add(text);
                    }
                }
            }
            catch (Exception ex) { AppLog.Warn("Certificado web: no se pudieron leer las direcciones de red: " + ex.Message); }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Splits what the user typed (commas, semicolons or spaces) into valid names or addresses; null when something is not valid.</summary>
        public static List<string> ParseExtraNames(string text, out string problem)
        {
            problem = null;
            var result = new List<string>();
            foreach (var item in (text ?? "").Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                IPAddress ip;
                if (IPAddress.TryParse(item, out ip) || System.Text.RegularExpressions.Regex.IsMatch(item, @"^[A-Za-z0-9]([A-Za-z0-9.\-]{0,251}[A-Za-z0-9])?$")) result.Add(item);
                else { problem = "«" + item + "» no es un nombre ni una dirección IP válidos."; return null; }
            }
            return result;
        }

        /// <summary>
        /// Makes a new authority and its server certificate (valid for the default names plus <paramref name="extra"/>) and returns the names it covers.
        /// The devices have to install the new authority: the old one stops being of any use.
        /// </summary>
        public static List<string> Create(SecretStore secrets, IEnumerable<string> extra)
        {
            var names = DefaultNames().Concat(extra ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var now = DateTimeOffset.UtcNow;
            using (var caKey = RSA.Create(2048))
            {
                var caRequest = new CertificateRequest("CN=Anaquel (autoridad local de " + Environment.MachineName + ")", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true)); // can sign certificates, but not other authorities
                caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
                caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));

                using (var ca = caRequest.CreateSelfSigned(now.AddDays(-1), now.AddYears(CaYears)))
                {
                    var caPassword = Convert.ToBase64String(RandomBytes(18));
                    secrets.Set(CaSecret, caPassword + "|" + Convert.ToBase64String(ca.Export(X509ContentType.Pfx, caPassword)));
                    Directory.CreateDirectory(Folder);
                    File.WriteAllBytes(CaFile, ca.Export(X509ContentType.Cert)); // public part only
                    IssueServer(secrets, ca, names);
                }
            }
            AppLog.Info("Certificado web creado (autoridad nueva) para: " + string.Join(", ", names));
            return names;
        }

        /// <summary>
        /// Issues the server certificate again with the kept authority when it ends within <see cref="RenewDaysBefore"/> days or does not cover a current
        /// name or address of this computer (a new IP from the router, a name added in the settings). The devices need nothing: they trust the same authority.
        /// Covered names are never dropped, so a VPN address that is down at the moment keeps working. Returns why it was renewed, or null.
        /// </summary>
        public static string RenewIfNeeded(SecretStore secrets, IEnumerable<string> extra)
        {
            if (!Exists(secrets)) return null;
            using (var ca = LoadPfx(secrets, CaSecret))
            {
                if (ca == null) return null; // made before 1.24.5: see IsLegacy
                var covered = CoveredNames();
                var missing = DefaultNames().Concat(extra ?? Enumerable.Empty<string>()).Where(n => !covered.Contains(n, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                DateTime ends;
                using (var server = LoadServer(secrets)) ends = server?.NotAfter ?? DateTime.MinValue;

                string reason = null;
                if (ends < DateTime.Now.AddDays(RenewDaysBefore)) reason = "caducaba el " + ends.ToString("dd/MM/yyyy");
                else if (missing.Count > 0) reason = "faltaba " + string.Join(", ", missing);
                if (reason == null) return null;
                if (ca.NotAfter < DateTime.Now.AddDays(1))
                {
                    AppLog.Warn("Certificado web: la autoridad ha caducado; hay que crear un certificado nuevo e instalarlo otra vez");
                    return null;
                }
                IssueServer(secrets, ca, covered.Concat(missing).ToList());
                AppLog.Info("Certificado web renovado (" + reason + "); los dispositivos no tienen que hacer nada");
                return reason;
            }
        }

        /// <summary>A certificate made before 1.24.5: its server part lasts 10 years (the iPhone and the iPad refuse it) and it cannot be renewed.</summary>
        public static bool IsLegacy(SecretStore secrets) => Exists(secrets) && !secrets.Has(CaSecret);

        /// <summary>Signs a server certificate for <paramref name="names"/> with the authority and keeps it with its key.</summary>
        static void IssueServer(SecretStore secrets, X509Certificate2 ca, List<string> names)
        {
            var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
            var notAfter = DateTimeOffset.UtcNow.AddDays(ServerDays);
            if (notAfter > ca.NotAfter) notAfter = ca.NotAfter; // a certificate cannot outlive its issuer

            byte[] pfx;
            var password = Convert.ToBase64String(RandomBytes(18));
            using (var serverKey = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=Anaquel (" + Environment.MachineName + ")", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // server authentication
                request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
                var caIdentifier = ca.Extensions.OfType<X509SubjectKeyIdentifierExtension>().First().SubjectKeyIdentifier;
                request.CertificateExtensions.Add(AuthorityKeyIdentifier(caIdentifier));

                var alternative = new SubjectAlternativeNameBuilder();
                foreach (var name in names)
                {
                    IPAddress ip;
                    if (IPAddress.TryParse(name, out ip)) alternative.AddIpAddress(ip); else alternative.AddDnsName(name);
                }
                request.CertificateExtensions.Add(alternative.Build());

                var serial = RandomBytes(16);
                serial[0] &= 0x7F; // a positive number
                using (var signed = request.Create(ca, notBefore, notAfter, serial))
                using (var withKey = signed.CopyWithPrivateKey(serverKey))
                    pfx = withKey.Export(X509ContentType.Pfx, password);
            }

            Directory.CreateDirectory(Folder);
            File.WriteAllText(NamesFile, string.Join("\n", names), new UTF8Encoding(false));
            secrets.Set(PfxSecret, password + "|" + Convert.ToBase64String(pfx));
        }

        static List<string> CoveredNames() =>
            File.Exists(NamesFile) ? File.ReadAllText(NamesFile).Split('\n').Select(n => n.Trim()).Where(n => n.Length > 0).ToList() : new List<string>();

        static X509Extension AuthorityKeyIdentifier(string subjectKeyIdentifierHex)
        {
            var id = new byte[subjectKeyIdentifierHex.Length / 2];
            for (var i = 0; i < id.Length; i++) id[i] = Convert.ToByte(subjectKeyIdentifierHex.Substring(i * 2, 2), 16);
            var value = new byte[4 + id.Length]; // SEQUENCE { [0] keyIdentifier }
            value[0] = 0x30;
            value[1] = (byte)(2 + id.Length);
            value[2] = 0x80;
            value[3] = (byte)id.Length;
            Array.Copy(id, 0, value, 4, id.Length);
            return new X509Extension(new Oid("2.5.29.35"), value, false);
        }

        static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }

        public static bool Exists(SecretStore secrets) => secrets.Has(PfxSecret) && File.Exists(CaFile);

        /// <summary>The server certificate with its key, ready for the TLS handshake; null when none was made.</summary>
        public static X509Certificate2 LoadServer(SecretStore secrets) => LoadPfx(secrets, PfxSecret);

        /// <summary>A certificate with its key kept as "password|PFX in base64"; null when there is none or it cannot be read.</summary>
        static X509Certificate2 LoadPfx(SecretStore secrets, string secret)
        {
            var raw = secrets.Get(secret);
            if (string.IsNullOrEmpty(raw)) return null;
            var bar = raw.IndexOf('|');
            if (bar < 0) return null;
            try { return new X509Certificate2(Convert.FromBase64String(raw.Substring(bar + 1)), raw.Substring(0, bar), X509KeyStorageFlags.UserKeySet); }
            catch (Exception ex)
            {
                AppLog.Warn("Certificado web: no se pudo cargar (" + secret + "): " + ex.Message);
                return null;
            }
        }

        /// <summary>For the settings window: what the certificate covers and until when.</summary>
        public static string Describe(SecretStore secrets)
        {
            if (!Exists(secrets)) return "Todavía no hay certificado.";
            try
            {
                using (var ca = new X509Certificate2(CaFile))
                using (var server = LoadServer(secrets))
                {
                    var names = string.Join(", ", CoveredNames());
                    if (IsLegacy(secrets))
                        return "Certificado hecho para: " + names + ". Es de una versión anterior de Anaquel: dura demasiado para el iPhone y el iPad (no lo aceptan) y no se puede renovar. "
                             + "Crea uno nuevo e instálalo otra vez en los dispositivos; desde ahora se renovará solo.";
                    return "Certificado hecho para: " + names + ". El del servidor vale hasta el " + (server?.NotAfter.ToString("dd/MM/yyyy") ?? "?")
                         + " y se renueva solo (también si cambia la dirección del equipo); la autoridad que instalan los dispositivos vale hasta el " + ca.NotAfter.ToString("dd/MM/yyyy") + ".";
                }
            }
            catch (Exception) { return "Hay un certificado, pero no se puede leer: crea uno nuevo."; }
        }
    }
}
