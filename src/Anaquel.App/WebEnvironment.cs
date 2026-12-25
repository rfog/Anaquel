using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Anaquel
{
    /// <summary>
    /// One WebView2 environment for the whole app (preview pane and the off-screen PDF renderer), with its user data under the app's
    /// own data folder rather than next to the exe, which may not be writable and would also mix test runs with the real profile.
    /// </summary>
    internal static class WebEnvironment
    {
        static Task<CoreWebView2Environment> _environment;

        public static Task<CoreWebView2Environment> GetAsync() =>
            _environment ?? (_environment = CoreWebView2Environment.CreateAsync(null, Path.Combine(Config.Dir, "WebView2")));
    }
}
