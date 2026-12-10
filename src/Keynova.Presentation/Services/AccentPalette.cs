using Avalonia.Media;
using Keynova.Application.Settings;

namespace Keynova.Presentation.Services;

/// <summary>Accent colours with a shade for each theme, picked to stay readable on that theme's background.</summary>
public static class AccentPalette
{
    private static readonly Dictionary<AccentColor, (Color Dark, Color Light)> Shades = new()
    {
        [AccentColor.Indigo] = (Color.Parse("#8B9AFF"), Color.Parse("#5465E8")),
        [AccentColor.Blue] = (Color.Parse("#60A5FA"), Color.Parse("#2563EB")),
        [AccentColor.Teal] = (Color.Parse("#2DD4BF"), Color.Parse("#0D9488")),
        [AccentColor.Green] = (Color.Parse("#4ADE80"), Color.Parse("#16A34A")),
        [AccentColor.Amber] = (Color.Parse("#FBBF24"), Color.Parse("#B45309")),
        [AccentColor.Orange] = (Color.Parse("#FB923C"), Color.Parse("#EA580C")),
        [AccentColor.Pink] = (Color.Parse("#F472B6"), Color.Parse("#DB2777")),
        [AccentColor.Purple] = (Color.Parse("#C084FC"), Color.Parse("#9333EA")),
    };

    /// <summary>The colour for <paramref name="accent"/>; <paramref name="system"/> is the OS accent, used for <see cref="AccentColor.System"/>.</summary>
    public static Color For(AccentColor accent, bool dark, Color? system = null)
    {
        if (accent == AccentColor.System)
        {
            return system ?? For(AccentColor.Indigo, dark);
        }

        var (darkShade, lightShade) = Shades.GetValueOrDefault(accent, Shades[AccentColor.Indigo]);
        return dark ? darkShade : lightShade;
    }

    public static string Name(AccentColor accent) => accent switch
    {
        AccentColor.System => "System accent colour",
        _ => accent.ToString(),
    };
}
