using System;
using System.Reflection;

namespace Anaquel
{
    /// <summary>The version of the program as the person knows it (1.24.1), from the version set in the project.</summary>
    internal static class AppVersion
    {
        public static string Text
        {
            get
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                return version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
            }
        }
    }
}
