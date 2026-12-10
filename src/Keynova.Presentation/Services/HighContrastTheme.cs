using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Keynova.Platform.Abstractions;

namespace Keynova.Presentation.Services;

/// <summary>Keynova's theme variants beyond Fluent's Light and Dark.</summary>
public static class KeynovaThemes
{
    /// <summary>High contrast on a dark background; Fluent controls use their dark styles.</summary>
    public static ThemeVariant HighContrastDark { get; } = new("HighContrastDark", ThemeVariant.Dark);

    /// <summary>High contrast on a light background (e.g. Windows "Desert"); Fluent controls use their light styles.</summary>
    public static ThemeVariant HighContrastLight { get; } = new("HighContrastLight", ThemeVariant.Light);
}

/// <summary>
/// Builds the high-contrast colour tokens: solid surfaces, text and borders in the text colour, a thick
/// highlight-coloured border instead of a tinted background for the selection, no translucency or soft shadows.
/// </summary>
public static class HighContrastTheme
{
    /// <summary>White on black with Windows' default highlight and link colours; used where the system has no palette.</summary>
    public static HighContrastPalette DefaultPalette { get; } = new(0xFF000000, 0xFFFFFFFF, 0xFF1AEBFF, 0xFF000000, 0xFFA6A6A6, 0xFFFFFF00);

    public static bool IsLight(HighContrastPalette palette) => Luminance(Color.FromUInt32(palette.Background)) > 0.5;

    public static ResourceDictionary Build(HighContrastPalette palette)
    {
        var background = Color.FromUInt32(palette.Background);
        var text = Color.FromUInt32(palette.Text);
        var light = IsLight(palette);
        var colors = new Dictionary<string, Color>
        {
            ["WindowBackgroundColor"] = background,
            ["SurfaceBackgroundColor"] = background,
            ["SelectedBackgroundColor"] = background,
            ["HoverBackgroundColor"] = background,
            ["NoticeBackgroundColor"] = background,
            ["SegmentBackgroundColor"] = background,
            ["BorderColor"] = text,
            ["PrimaryTextColor"] = text,
            ["SecondaryTextColor"] = text,
            ["MutedTextColor"] = Color.FromUInt32(palette.Disabled),
            ["AccentColor"] = Color.FromUInt32(palette.Link),
            ["ErrorColor"] = light ? Color.FromRgb(0xA0, 0x00, 0x00) : Color.FromRgb(0xFF, 0x8A, 0x8A),
            ["SuccessColor"] = light ? Color.FromRgb(0x00, 0x60, 0x00) : Color.FromRgb(0x7C, 0xFF, 0x7C),
            ["SelectionBorderColor"] = Color.FromUInt32(palette.Highlight),
        };

        var dictionary = new ResourceDictionary();
        foreach (var (key, color) in colors)
        {
            dictionary[key] = color;
            dictionary[key[..^"Color".Length] + "Brush"] = new SolidColorBrush(color);
        }

        // Window background has a "Background" brush name; the translucent variant is solid here.
        dictionary["WindowBackgroundTranslucentBrush"] = new SolidColorBrush(background);
        dictionary["SelectionBorderThickness"] = new Thickness(2);
        dictionary["WindowShadow"] = new BoxShadows(new BoxShadow { Spread = 2, Color = text });
        dictionary["PopupShadow"] = new BoxShadows(new BoxShadow { Spread = 1, Color = text });
        return dictionary;
    }

    /// <summary>
    /// Installs the tokens for <paramref name="variant"/> in the application's resources, and gives Fluent's own
    /// controls (toggles, sliders) the highlight colour as their accent.
    /// </summary>
    public static void Install(Avalonia.Application application, ThemeVariant variant, HighContrastPalette palette)
    {
        application.Resources.ThemeDictionaries[variant] = Build(palette);
        LendFluentAccent(application, variant, Color.FromUInt32(palette.Highlight));
    }

    /// <summary>
    /// Fluent only has Light and Dark palettes, so a custom variant's controls use the palette it inherits; that
    /// palette's accent is set here, and <see cref="ThemeController.ApplyAccent"/> gives the chosen accent back.
    /// </summary>
    public static void LendFluentAccent(Avalonia.Application application, ThemeVariant variant, Color accent)
    {
        if (variant.InheritVariant is ThemeVariant inherited
            && application.Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>().FirstOrDefault() is { } fluent
            && fluent.Palettes.TryGetValue(inherited, out var fluentPalette))
        {
            fluentPalette.Accent = accent;
        }
    }

    /// <summary>WCAG contrast ratio between two colours (1–21).</summary>
    public static double ContrastRatio(Color a, Color b)
    {
        var (lighter, darker) = Luminance(a) > Luminance(b) ? (Luminance(a), Luminance(b)) : (Luminance(b), Luminance(a));
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>WCAG relative luminance.</summary>
    public static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }
}

/// <summary>An extension's colour scheme as a theme variant on top of Keynova's dark or light theme.</summary>
public static class SchemeTheme
{
    private static readonly Dictionary<string, ThemeVariant> Variants = new(StringComparer.Ordinal);

    /// <summary>One variant per scheme, inheriting dark or light so every token it leaves out keeps Keynova's value.</summary>
    public static ThemeVariant VariantFor(Keynova.Application.Settings.ColorScheme scheme)
    {
        lock (Variants)
        {
            var key = (scheme.IsDark ? "dark:" : "light:") + scheme.Id;
            if (!Variants.TryGetValue(key, out var variant))
            {
                variant = new ThemeVariant("Scheme:" + key, scheme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light);
                Variants[key] = variant;
            }

            return variant;
        }
    }

    public static bool IsScheme(ThemeVariant? variant) => variant?.Key is string key && key.StartsWith("Scheme:", StringComparison.Ordinal);

    public static ResourceDictionary Build(Keynova.Application.Settings.ColorScheme scheme)
    {
        var dictionary = new ResourceDictionary();
        foreach (var (token, value) in scheme.Colors)
        {
            var color = Color.FromUInt32(value);
            dictionary[token + "Color"] = color;
            dictionary[token + "Brush"] = new SolidColorBrush(color);
        }

        if (scheme.Colors.TryGetValue("WindowBackground", out var background))
        {
            // Same translucency as Keynova's own themes, for the blurred window.
            dictionary["WindowBackgroundTranslucentBrush"] = new SolidColorBrush(Color.FromUInt32((background & 0x00FFFFFF) | (scheme.IsDark ? 0xD6000000u : 0xDE000000u)));
        }

        return dictionary;
    }

    public static void Install(Avalonia.Application application, ThemeVariant variant, Keynova.Application.Settings.ColorScheme scheme)
    {
        application.Resources.ThemeDictionaries[variant] = Build(scheme);
        if (scheme.Colors.TryGetValue("Accent", out var accent))
        {
            HighContrastTheme.LendFluentAccent(application, variant, Color.FromUInt32(accent));
        }
    }
}
