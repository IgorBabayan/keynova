using Keynova.Application.Catalog;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;

namespace Keynova.Application.Applications;

/// <param name="PreferExistingWindow">Activate a running window instead of starting another instance.</param>
/// <param name="Elevated">Start with administrator rights (always a new instance).</param>
/// <param name="Arguments">Extra arguments (always a new instance).</param>
public sealed record OpenOptions(bool PreferExistingWindow, bool Elevated = false, string? Arguments = null);

/// <summary>Opens applications consistently for the launcher, global shortcuts and the command line.</summary>
public sealed class ApplicationOpener(
    IApplicationLauncher launcher,
    IWindowActivationService activation,
    ILogger<ApplicationOpener> logger,
    IUsageStore? usage = null,
    ISettingsService? settings = null,
    TimeProvider? time = null)
{
    public bool CanActivateExisting => activation.IsSupported;

    /// <summary>Opens <paramref name="app"/> and, when usage tracking is on, records it for ranking.</summary>
    public async Task<LaunchResult> OpenAsync(AppEntry app, OpenOptions options, CancellationToken cancellationToken = default)
    {
        LaunchResult result;
        var activate = options.PreferExistingWindow && !options.Elevated && string.IsNullOrEmpty(options.Arguments) && activation.IsSupported;
        if (activate && activation.TryActivate(app))
        {
            logger.LogDebug("Activated the running {App}", app.DisplayName);
            result = LaunchResult.Success;
        }
        else
        {
            result = await launcher.LaunchAsync(WithArguments(app, options.Arguments), options.Elevated, cancellationToken).ConfigureAwait(false);
        }

        if (result.Status == LaunchStatus.Success && usage is not null && settings?.Current.General.TrackUsage != false)
        {
            usage.Record(ApplicationCatalog.ItemIdFor(app), (time ?? TimeProvider.System).GetUtcNow());
        }

        return result;
    }

    /// <summary>
    /// Arguments go to the real executable when it is known; a shortcut file would ignore them.
    /// The path and the arguments always stay separate.
    /// </summary>
    public static AppEntry WithArguments(AppEntry app, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return app;
        }

        return app.ExecutablePath is { Length: > 0 } executable
            ? app with { LaunchTarget = executable, Arguments = arguments.Trim() }
            : app with { Arguments = arguments.Trim() };
    }
}
