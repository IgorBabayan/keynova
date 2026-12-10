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

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);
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
}

/// <summary>Ends the process from any thread.</summary>
public sealed class DesktopAppLifetime : IAppLifetime
{
    public void Shutdown() => Dispatcher.UIThread.Post(() =>
        (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
}

/// <summary>Applies the theme setting to the application, live.</summary>
public sealed class ThemeController(ISettingsService settings, IUiDispatcher ui)
{
    public static ThemeVariant ToVariant(ThemeMode mode) => mode switch
    {
        ThemeMode.Dark => ThemeVariant.Dark,
        ThemeMode.Light => ThemeVariant.Light,
        _ => ThemeVariant.Default,
    };

    public void Attach(Avalonia.Application application)
    {
        application.RequestedThemeVariant = ToVariant(settings.Current.Appearance.Theme);
        ApplyAccent(application, settings.Current.Appearance.Accent);
        settings.Changed += (_, updated) => ui.Post(() =>
        {
            application.RequestedThemeVariant = ToVariant(updated.Appearance.Theme);
            ApplyAccent(application, updated.Appearance.Accent);
        });

        // "System accent colour" follows the OS when the user changes it there.
        if (application.PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += (_, _) => ui.Post(() =>
            {
                if (settings.Current.Appearance.Accent == AccentColor.System)
                {
                    ApplyAccent(application, AccentColor.System);
                }
            });
        }
    }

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

            if (dictionary.TryGetValue("AccentColor", out var current) && current is Color existing && existing == color)
            {
                continue;
            }

            dictionary["AccentColor"] = color;
            dictionary["AccentBrush"] = new SolidColorBrush(color);
            if (application.Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>().FirstOrDefault() is { } fluent
                && fluent.Palettes.TryGetValue(variant, out var palette))
            {
                palette.Accent = color;
            }
        }
    }
}
