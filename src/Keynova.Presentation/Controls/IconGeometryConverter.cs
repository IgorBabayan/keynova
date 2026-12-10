using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Keynova.Presentation.Controls;

/// <summary>Resolves an icon key such as "refresh" to the <c>Icon.refresh</c> geometry resource.</summary>
public sealed class IconGeometryConverter : IValueConverter
{
    public static IconGeometryConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value as string ?? "app";
        if (Avalonia.Application.Current is not { } app)
        {
            return null;
        }

        var theme = app.ActualThemeVariant;
        if (app.TryGetResource("Icon." + key, theme, out var geometry) && geometry is Geometry found)
        {
            return found;
        }

        return app.TryGetResource("Icon.app", theme, out var fallback) ? fallback : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
