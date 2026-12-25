using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using MaterialDesignColors;
using MaterialDesignColors.ColorManipulation;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>Look of the app: light/dark base, the two accent colors, contrast, and the font of every window.</summary>
    internal sealed class ThemeSettings
    {
        /// <summary>Light, Dark or System (follows Windows).</summary>
        public string Base { get; set; } = "Light";
        public string Primary { get; set; } = "Blue";
        public string Secondary { get; set; } = "Amber";

        /// <summary>Normal or High: High pushes text/background contrast up (WCAG 7:1).</summary>
        public string Contrast { get; set; } = "Normal";
        public string FontFamily { get; set; } = "Segoe UI";
        public double FontSize { get; set; } = 13;
    }

    internal static class ThemeService
    {
        // The Material palette names that make sense as an accent (the gray ones have no color to show)
        public static IReadOnlyList<string> AccentNames { get; } = new[]
        {
            "Red", "Pink", "Purple", "DeepPurple", "Indigo", "Blue", "LightBlue", "Cyan", "Teal", "Green", "LightGreen",
            "Lime", "Yellow", "Amber", "Orange", "DeepOrange", "Brown", "BlueGrey", "Grey",
        };

        public static Color Swatch(string name)
        {
            if (!Enum.TryParse(name, out MaterialDesignColor key)) key = MaterialDesignColor.Teal;
            return SwatchHelper.Lookup[key];
        }

        static bool WindowsPrefersDark()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
            }
            catch (Exception) { return false; }
        }

        static bool _dark;

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", EntryPoint = "#135")]
        static extern int SetPreferredAppMode(int mode);

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", EntryPoint = "#136")]
        static extern void FlushMenuThemes();

        /// <summary>
        /// Makes the native Explorer view (and context menus) follow the app theme instead of the Windows one. Undocumented uxtheme
        /// ordinals, so any failure is ignored and the view just keeps the system look.
        /// </summary>
        static void ApplyNativeTheme(bool dark)
        {
            try { SetPreferredAppMode(dark ? 2 : 3); FlushMenuThemes(); }
            catch (Exception) { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Windows 11 only: paints the title bar in the chrome color instead of the system accent (older Windows ignores it).</summary>
        public static void StyleTitleBar(Window window)
        {
            try
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero) return;
                int dark = _dark ? 1 : 0;
                DwmSetWindowAttribute(handle, 20, ref dark, 4);
                int caption = _dark ? 0x2E2B2B : 0xF7F5F4; // COLORREF is 0x00BBGGRR
                int text = _dark ? 0xEEEEEE : 0x222222;
                DwmSetWindowAttribute(handle, 35, ref caption, 4);
                DwmSetWindowAttribute(handle, 36, ref text, 4);
            }
            catch (Exception) { }
        }

        public static bool IsDark(ThemeSettings settings) =>
            settings.Base == "Dark" || (settings.Base == "System" && WindowsPrefersDark());

        /// <summary>Applies the settings to the running app; windows already open follow because they use dynamic resources.</summary>
        public static void Apply(ThemeSettings settings)
        {
            try
            {
                var helper = new PaletteHelper();
                var theme = helper.GetTheme();
                theme.SetBaseTheme(IsDark(settings) ? BaseTheme.Dark : BaseTheme.Light);
                theme.SetPrimaryColor(Swatch(settings.Primary));
                theme.SetSecondaryColor(Swatch(settings.Secondary));
                var high = settings.Contrast == "High";
                theme.ColorAdjustment = new ColorAdjustment
                {
                    DesiredContrastRatio = high ? 7f : 4.5f,
                    Contrast = high ? Contrast.High : Contrast.Medium,
                    Colors = ColorSelection.All,
                };
                helper.SetTheme(theme);

                var resources = Application.Current.Resources;
                var dark = IsDark(settings);
                    resources["AnaquelDivider"] = new SolidColorBrush(dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0, 0, 0));
                resources["AnaquelChrome"] = new SolidColorBrush(dark ? Color.FromRgb(0x2B, 0x2B, 0x2E) : Color.FromRgb(0xF4, 0xF5, 0xF7));
                _dark = dark;
                ApplyNativeTheme(dark);
                foreach (Window window in Application.Current.Windows) StyleTitleBar(window);
                resources["AnaquelFontFamily"] = new FontFamily(string.IsNullOrWhiteSpace(settings.FontFamily) ? "Segoe UI" : settings.FontFamily);
                resources["AnaquelFontSize"] = Math.Max(9, Math.Min(24, settings.FontSize));
            }
            catch (Exception ex) { App.Log("ThemeService.Apply", ex); }
        }
    }
}
