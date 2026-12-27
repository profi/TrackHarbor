using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using ThemeMode = MusicDownloader.Core.ThemeMode;

namespace MusicDownloader.App;

/// <summary>Applies the chosen palette, follows the Windows app theme, and matches window title bars to it.</summary>
internal static class ThemeManager
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int UseImmersiveDarkMode = 20;
    private const int CaptionColor = 35;

    private static ThemeMode mode;
    private static bool isDark;

    public static void Apply(ThemeMode requested)
    {
        mode = requested;
        isDark = requested == ThemeMode.Dark || (requested == ThemeMode.System && WindowsUsesDarkApps());

        // App.xaml keeps the palette first, so replacing that entry updates every DynamicResource.
        var source = isDark ? "Themes/Dark.xaml" : "Themes/Light.xaml";
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/" + typeof(ThemeManager).Assembly.GetName().Name + ";component/" + source, UriKind.Relative) };
        foreach (Window window in Application.Current.Windows) PaintTitleBar(window);
    }

    /// <summary>Gives a window the themed background, text and title bar. Call before showing it.</summary>
    public static void Attach(Window window)
    {
        window.SetResourceReference(FrameworkElement.StyleProperty, "ThemedWindow");
        window.SourceInitialized += (_, _) => PaintTitleBar(window);
    }

    public static void StartFollowingWindows() => SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

    // SystemEvents is static, so a handler left behind would outlive the app's windows.
    public static void StopFollowingWindows() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (mode == ThemeMode.System && WindowsUsesDarkApps() != isDark) Apply(mode);
        });
    }

    private static bool WindowsUsesDarkApps() =>
        Registry.GetValue(PersonalizeKey, "AppsUseLightTheme", 1) is 0;

    private static void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var dark = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));

        // Windows 10 rejects the caption color and keeps its plain light or dark title bar.
        if (window.TryFindResource("AppBackgroundBrush") is not SolidColorBrush { Color: var color }) return;
        var colorRef = color.R | (color.G << 8) | (color.B << 16);
        _ = DwmSetWindowAttribute(handle, CaptionColor, ref colorRef, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
