using System;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;

namespace Anaquel
{
    /// <summary>
    /// Links to documents: <c>anaquel://doc/&lt;uuid&gt;</c> (plus <c>#page=N</c> for a PDF). The UUID is the document's id in <see cref="DocRelations"/>, which
    /// follows the file when it is moved or renamed, so a link written in a note keeps working. Windows opens such a link with Anaquel through a per-user
    /// protocol registration (no administrator needed); a running Anaquel receives it through <see cref="SingleInstance"/>.
    /// </summary>
    internal static class DocLinks
    {
        public const string Scheme = "anaquel";
        const string Prefix = "anaquel://doc/";

        public static bool IsLink(string text) => text != null && text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>The link to a document (its UUID is created if it has none), optionally to a page of a PDF.</summary>
        public static string Url(string path, int page = 0)
        {
            string id;
            return DocRelations.IdsFor(new[] { path }).TryGetValue(path, out id) ? Compose(id, page) : null;
        }

        public static string Compose(string id, int page) => Prefix + id + (page > 1 ? "#page=" + page.ToString(CultureInfo.InvariantCulture) : "");

        public static bool TryParse(string url, out string id, out int page)
        {
            id = null;
            page = 0;
            if (!IsLink(url)) return false;
            var rest = url.Substring(Prefix.Length);
            var hash = rest.IndexOf('#');
            if (hash >= 0)
            {
                var fragment = rest.Substring(hash + 1);
                rest = rest.Substring(0, hash);
                if (fragment.StartsWith("page=", StringComparison.OrdinalIgnoreCase)) int.TryParse(fragment.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out page);
            }
            Guid parsed;
            if (!Guid.TryParse(rest.Trim('/', ' '), out parsed)) return false;
            id = parsed.ToString("D");
            return true;
        }

        /// <summary>
        /// Makes Windows hand <c>anaquel://</c> links to this program. Only for the real data folder: an automated test on isolated data must not take the
        /// link over from the installed app. Rewritten whenever the executable moved (an update in another folder, a portable copy).
        /// </summary>
        public static void RegisterProtocol()
        {
            if (!Config.IsDefaultDir) return;
            try
            {
                var command = "\"" + Process.GetCurrentProcess().MainModule.FileName + "\" \"%1\"";
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Scheme))
                {
                    if ((key.GetValue("URL Protocol") as string) == null) { key.SetValue("", "URL:Anaquel"); key.SetValue("URL Protocol", ""); }
                    using (var open = key.CreateSubKey(@"shell\open\command"))
                        if ((open.GetValue("") as string) != command) open.SetValue("", command);
                }
            }
            catch (Exception ex) { AppLog.Warn("No se pudo registrar el protocolo anaquel://: " + ex.Message); }
        }
    }
}
