using Avalonia.Controls;
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Keynova.Application.Instance;
using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation.Services;

/// <summary>Marshals work to the UI thread. Replaceable in tests.</summary>
public interface IUiDispatcher
{
    bool CheckAccess();

    void Post(Action action);
}

/// <summary>
/// Marshals work to the UI thread. Created on the UI thread, it keeps that dispatcher: background callers then never
/// look up <see cref="Dispatcher.UIThread"/> themselves, which makes the calling thread the UI thread whenever none is
/// registered yet (as between headless UI tests) and leaves the real UI thread unable to render. Created anywhere
/// else (as when the host is composed without a UI), it never creates a dispatcher and looks the UI thread up per call.
/// </summary>
public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher? _dispatcher = Dispatcher.FromThread(Thread.CurrentThread) is { } current && current == Dispatcher.UIThread
        ? current
        : null;

    public bool CheckAccess() => (_dispatcher ?? Dispatcher.UIThread).CheckAccess();

    public void Post(Action action) => (_dispatcher ?? Dispatcher.UIThread).Post(action);
}

/// <summary>Decoded application icons, loaded once and shared by every row that shows them.</summary>
public interface IIconCache
{
    /// <summary>Pixel size requested from the platform; large enough for 28 dip icons at 200 % scaling.</summary>
    const int PixelSize = 64;

    IImage? TryGet(AppEntry app);

    /// <summary>Loads the icon in the background; <paramref name="loaded"/> runs on the UI thread.</summary>
    void Request(AppEntry app, Action<IImage> loaded);

    /// <summary>Warms the cache for <paramref name="apps"/> at low priority.</summary>
    Task PreloadAsync(IReadOnlyList<AppEntry> apps, CancellationToken cancellationToken);
}

public sealed class IconCache(IApplicationIconProvider provider, IUiDispatcher ui, ILogger<IconCache> logger) : IIconCache
{
    private readonly ConcurrentDictionary<string, Bitmap?> _loaded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<Bitmap?>> _pending = new(StringComparer.Ordinal);

    public IImage? TryGet(AppEntry app) => _loaded.TryGetValue(CacheKey(app), out var bitmap) ? bitmap : null;

    public void Request(AppEntry app, Action<IImage> loaded)
    {
        var key = CacheKey(app);
        if (_loaded.TryGetValue(key, out var cached))
        {
            if (cached is not null)
            {
                loaded(cached);
            }

            return;
        }

        _ = DeliverAsync(LoadAsync(app, key, CancellationToken.None), loaded);
    }

    public async Task PreloadAsync(IReadOnlyList<AppEntry> apps, CancellationToken cancellationToken)
    {
        foreach (var app in apps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = CacheKey(app);
            if (!_loaded.ContainsKey(key))
            {
                await LoadAsync(app, key, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Copies straight BGRA pixels into an Avalonia bitmap. Safe off the UI thread.</summary>
    public static unsafe Bitmap ToBitmap(IconImage image)
    {
        fixed (byte* pixels = image.Pixels)
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, (nint)pixels,
                new PixelSize(image.Width, image.Height), new Vector(96, 96), image.Width * 4);
        }
    }

    private static string CacheKey(AppEntry app) => app.Id;

    private async Task DeliverAsync(Task<Bitmap?> load, Action<IImage> loaded)
    {
        var bitmap = await load.ConfigureAwait(false);
        if (bitmap is not null)
        {
            ui.Post(() => loaded(bitmap));
        }
    }

    private Task<Bitmap?> LoadAsync(AppEntry app, string key, CancellationToken cancellationToken) =>
        _pending.GetOrAdd(key, _key => Task.Run(async () =>
        {
            try
            {
                var image = await provider.GetIconAsync(app, IIconCache.PixelSize, cancellationToken).ConfigureAwait(false);
                var bitmap = image is null ? null : ToBitmap(image);
                _loaded[key] = bitmap;
                return bitmap;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not load icon for {App}", app.DisplayName);
                _loaded[key] = null;
                return null;
            }
            finally
            {
                _pending.TryRemove(key, out _);
            }
        }, CancellationToken.None));
}

public sealed class AvaloniaClipboardService : IClipboardService
{
    public async Task SetTextAsync(string text, CancellationToken cancellationToken)
    {
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault();
            if (window?.Clipboard is not { } clipboard)
            {
                throw new InvalidOperationException("The clipboard is not available.");
            }

            await clipboard.SetTextAsync(text);
        });
    }

    public async Task<string?> GetTextAsync(CancellationToken cancellationToken) =>
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault();
            return window?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
        });
}

/// <summary>Ends the process from any thread.</summary>
public sealed class DesktopAppLifetime(ISingleInstanceService? instance = null, ShutdownWatchdog? watchdog = null) : IAppLifetime
{
    public void Shutdown()
    {
        // Before the UI thread is asked, as it may be the one that is stuck.
        watchdog?.Arm();
        instance?.StopAccepting();
        Dispatcher.UIThread.Post(() =>
            (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
    }
}

/// <summary>
/// Applies the theme setting to the application, live. "High contrast" (chosen, or asked for by the system while
/// the theme follows the system) swaps every colour token for a high-contrast set: the system's own contrast-theme
/// colours on Windows, white on black elsewhere.
/// </summary>
public sealed class ThemeController(ISettingsService settings, IUiDispatcher ui, ISystemPreferences? preferences = null, IColorSchemeProvider? schemes = null)
{
    private Avalonia.Application? _application;
    private bool _lentFluentAccent;
    private bool _systemHighContrast;
    private HighContrastPalette? _palette;
    private int _refreshing;

    public static ThemeVariant ToVariant(ThemeMode mode) => mode switch
    {
        ThemeMode.Dark => ThemeVariant.Dark,
        ThemeMode.Light => ThemeVariant.Light,
        ThemeMode.HighContrast => KeynovaThemes.HighContrastDark,
        _ => ThemeVariant.Default,
    };

    /// <summary>The variant to show: high contrast when chosen, or when the system asks and the theme follows it.</summary>
    public static ThemeVariant Resolve(ThemeMode mode, bool systemHighContrast, HighContrastPalette? palette)
    {
        if (mode == ThemeMode.HighContrast || (mode == ThemeMode.System && systemHighContrast))
        {
            return HighContrastTheme.IsLight(palette ?? HighContrastTheme.DefaultPalette) ? KeynovaThemes.HighContrastLight : KeynovaThemes.HighContrastDark;
        }

        return ToVariant(mode);
    }

    public void Attach(Avalonia.Application application)
    {
        _application = application;
        _systemHighContrast = PlatformAsksForHighContrast(application);
        ApplyAccent(application, settings.Current.Appearance.Accent);
        Apply();
        settings.Changed += (_, updated) => ui.Post(() =>
        {
            ApplyAccent(application, updated.Appearance.Accent);
            Apply();
        });

        if (application.PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += (_, _) => ui.Post(() =>
            {
                // "System accent colour", dark/light and contrast themes follow the OS when the user changes them there.
                if (settings.Current.Appearance.Accent == AccentColor.System)
                {
                    ApplyAccent(application, AccentColor.System);
                }

                Apply();
                Refresh();
            });
        }

        if (schemes is not null)
        {
            schemes.Changed += (_, _) => ui.Post(Apply);
        }

        // The platform service may need a moment (GNOME's setting is read by a helper), so it's read off the UI thread.
        Refresh();
    }

    /// <summary>Re-reads the system's contrast preference in the background and re-themes if it changed.</summary>
    public void Refresh()
    {
        if (_application is not { } application || Interlocked.Exchange(ref _refreshing, 1) != 0)
        {
            return;
        }

        var platformAsks = PlatformAsksForHighContrast(application);
        _ = Task.Run(() =>
        {
            try
            {
                var asks = platformAsks || preferences?.PrefersHighContrast == true;
                var palette = asks ? preferences?.HighContrastColors : null;
                ui.Post(() =>
                {
                    if (asks != _systemHighContrast || palette != _palette)
                    {
                        _systemHighContrast = asks;
                        _palette = palette;
                        Apply();
                    }
                });
            }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
            }
        });
    }

    private void Apply()
    {
        if (_application is not { } application)
        {
            return;
        }

        var appearance = settings.Current.Appearance;
        var variant = Resolve(appearance.Theme, _systemHighContrast, _palette);
        var lends = false;
        if (variant == KeynovaThemes.HighContrastDark || variant == KeynovaThemes.HighContrastLight)
        {
            HighContrastTheme.Install(application, variant, _palette ?? HighContrastTheme.DefaultPalette);
            lends = true;
        }
        else if (ChooseScheme(appearance, PlatformIsDark(application), schemes?.Schemes ?? []) is { } scheme)
        {
            variant = SchemeTheme.VariantFor(scheme);
            if (_lentFluentAccent)
            {
                ApplyAccent(application, appearance.Accent);
            }

            SchemeTheme.Install(application, variant, scheme);
            lends = scheme.Colors.ContainsKey("Accent");
        }

        if (!lends && _lentFluentAccent)
        {
            // Leaving high contrast or a scheme with its own accent: Fluent's palettes get the chosen accent back.
            ApplyAccent(application, appearance.Accent);
        }

        _lentFluentAccent = lends;
        application.RequestedThemeVariant = variant;
    }

    /// <summary>
    /// The extension colour scheme to show, if any: the one chosen for the dark or light theme, whichever is in use
    /// (the system's, when the theme follows it). High contrast never gets a scheme.
    /// </summary>
    public static ColorScheme? ChooseScheme(AppearanceSettings appearance, bool systemIsDark, IReadOnlyList<ColorScheme> available)
    {
        var dark = appearance.Theme switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            ThemeMode.System => systemIsDark,
            _ => (bool?)null,
        };
        if (dark is not { } isDark || (isDark ? appearance.DarkScheme : appearance.LightScheme) is not { } id)
        {
            return null;
        }

        return available.FirstOrDefault(s => s.Id == id && s.IsDark == isDark);
    }

    private static bool PlatformIsDark(Avalonia.Application application) =>
        application.PlatformSettings?.GetColorValues().ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Dark;

    private static bool PlatformAsksForHighContrast(Avalonia.Application application) =>
        application.PlatformSettings?.GetColorValues().ContrastPreference == Avalonia.Platform.ColorContrastPreference.High;

    /// <summary>
    /// Sets Keynova's accent tokens and Fluent's accent (toggles, sliders, focus) for both themes. Entries in the
    /// application's own theme dictionaries take precedence over the defaults in Tokens.axaml.
    /// </summary>
    public static void ApplyAccent(Avalonia.Application application, AccentColor accent)
    {
        var system = application.PlatformSettings?.GetColorValues().AccentColor1 is { A: > 0 } systemColor ? systemColor : (Color?)null;
        foreach (var (variant, dark) in new[] { (ThemeVariant.Dark, true), (ThemeVariant.Light, false) })
        {
            var color = AccentPalette.For(accent, dark, system);
            if (!application.Resources.ThemeDictionaries.TryGetValue(variant, out var provider) || provider is not ResourceDictionary dictionary)
            {
                dictionary = new ResourceDictionary();
                application.Resources.ThemeDictionaries[variant] = dictionary;
            }

            // Fluent's palette first: high contrast may have borrowed it.
            if (application.Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>().FirstOrDefault() is { } fluent
                && fluent.Palettes.TryGetValue(variant, out var palette) && palette.Accent != color)
            {
                palette.Accent = color;
            }

            if (dictionary.TryGetValue("AccentColor", out var current) && current is Color existing && existing == color)
            {
                continue;
            }

            dictionary["AccentColor"] = color;
            dictionary["AccentBrush"] = new SolidColorBrush(color);
        }
    }
}
