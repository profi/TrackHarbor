using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace MusicDownloader.App;

/// <summary>Attached properties that the control templates in Controls.xaml read.</summary>
public static class Ui
{
    /// <summary>A Segoe Fluent Icons glyph shown next to the control's content.</summary>
    public static readonly DependencyProperty IconProperty = Register("Icon", "");
    public static string GetIcon(DependencyObject target) => (string)target.GetValue(IconProperty);
    public static void SetIcon(DependencyObject target, string value) => target.SetValue(IconProperty, value);

    /// <summary>Hint shown inside an empty TextBox.</summary>
    public static readonly DependencyProperty PlaceholderProperty = Register("Placeholder", "");
    public static string GetPlaceholder(DependencyObject target) => (string)target.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject target, string value) => target.SetValue(PlaceholderProperty, value);

    /// <summary>Muted supporting text under a settings title.</summary>
    public static readonly DependencyProperty DescriptionProperty = Register("Description", "");
    public static string GetDescription(DependencyObject target) => (string)target.GetValue(DescriptionProperty);
    public static void SetDescription(DependencyObject target, string value) => target.SetValue(DescriptionProperty, value);

    /// <summary>The layer a button fades in over its background on hover and press.</summary>
    public static readonly DependencyProperty OverlayProperty = Register<Brush?>("Overlay", null);
    public static Brush? GetOverlay(DependencyObject target) => (Brush?)target.GetValue(OverlayProperty);
    public static void SetOverlay(DependencyObject target, Brush? value) => target.SetValue(OverlayProperty, value);

    /// <summary>Hides a button's text and keeps its icon.</summary>
    public static readonly DependencyProperty IconOnlyProperty = Register("IconOnly", false);
    public static bool GetIconOnly(DependencyObject target) => (bool)target.GetValue(IconOnlyProperty);
    public static void SetIconOnly(DependencyObject target, bool value) => target.SetValue(IconOnlyProperty, value);

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.RegisterAttached(name, typeof(T), typeof(Ui), new FrameworkPropertyMetadata(defaultValue));
}

/// <summary>True when a width is below the threshold given as the parameter.</summary>
public sealed class WidthBelowConverter : IValueConverter
{
    public static readonly WidthBelowConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double width && parameter is double threshold && width < threshold;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
