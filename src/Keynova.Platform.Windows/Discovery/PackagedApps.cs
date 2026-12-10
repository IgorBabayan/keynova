using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Keynova.Domain.Applications;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.Windows.Discovery;

/// <summary>Microsoft Store and other packaged (MSIX) apps, as listed in the shell's Applications folder.</summary>
public static partial class PackagedApps
{
    public const string IdPrefix = "msix:";
    public const string LaunchPrefix = @"shell:AppsFolder\";

    /// <summary>
    /// A packaged app's AppUserModelID: "PackageName_PublisherHash!AppId". Desktop apps in the same folder have
    /// other forms (a path, a plain ID) and are found through the Start Menu instead.
    /// </summary>
    public static bool IsPackagedAppId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? appUserModelId) =>
        appUserModelId is { Length: <= 512 } && PackagedAppIdPattern().IsMatch(appUserModelId);

    public static AppEntry? ToEntry(string? displayName, string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(displayName) || !IsPackagedAppId(appUserModelId))
        {
            return null;
        }

        // "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" → publisher and product words help searching.
        var name = displayName.Trim();
        var packageName = appUserModelId[..appUserModelId.IndexOf('_')];
        var keywords = packageName.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new AppEntry
        {
            Id = IdPrefix + appUserModelId.ToLowerInvariant(),
            DisplayName = name,
            LaunchTarget = LaunchPrefix + appUserModelId,
            Keywords = keywords,
            Source = ApplicationSource.Store,
        };
    }

    /// <summary>Adds packaged apps that the Start Menu scan didn't already find under the same name.</summary>
    public static IReadOnlyList<AppEntry> Merge(IReadOnlyList<AppEntry> startMenu, IReadOnlyList<AppEntry> packaged)
    {
        if (packaged.Count == 0)
        {
            return startMenu;
        }

        var names = new HashSet<string>(startMenu.Select(a => a.DisplayName), StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(startMenu.Select(a => a.Id), StringComparer.Ordinal);
        var merged = new List<AppEntry>(startMenu.Count + packaged.Count);
        merged.AddRange(startMenu);
        foreach (var app in packaged)
        {
            if (names.Add(app.DisplayName) && ids.Add(app.Id))
            {
                merged.Add(app);
            }
        }

        return merged;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-]*_[a-z0-9]{13}![A-Za-z0-9][A-Za-z0-9._\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackagedAppIdPattern();
}

/// <summary>Enumerates shell:AppsFolder on a short-lived STA thread (shell objects expect one).</summary>
[SupportedOSPlatform("windows")]
internal static class PackagedAppScanner
{
    public static Task<IReadOnlyList<AppEntry>> ScanAsync(ILogger logger, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<IReadOnlyList<AppEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.TrySetResult(Scan(cancellationToken));
            }
            catch (OperationCanceledException)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Microsoft Store apps could not be listed");
                completion.TrySetResult([]);
            }
        })
        {
            IsBackground = true,
            Name = "Keynova packaged apps",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static List<AppEntry> Scan(CancellationToken cancellationToken)
    {
        var apps = new List<AppEntry>();
        var hr = ShellNative.SHCreateItemFromParsingName("shell:AppsFolder", 0, ShellNative.IID_IShellItem2, out var folder);
        if (hr < 0 || folder is null)
        {
            throw new COMExceptionWithCode(hr, "The Applications folder is not available.");
        }

        hr = folder.BindToHandler(0, ShellNative.BHID_EnumItems, ShellNative.IID_IEnumShellItems, out var enumPointer);
        if (hr < 0 || enumPointer == 0)
        {
            throw new COMExceptionWithCode(hr, "The Applications folder could not be enumerated.");
        }

        IEnumShellItems items;
        unsafe
        {
            items = ComInterfaceMarshaller<IEnumShellItems>.ConvertToManaged((void*)enumPointer)!;
            ComInterfaceMarshaller<IEnumShellItems>.Free((void*)enumPointer);
        }

        while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1 && item is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.GetString(ShellNative.PKEY_AppUserModel_ID, out var idPointer) < 0)
            {
                continue;
            }

            var appUserModelId = ShellNative.TakeString(idPointer);
            if (!PackagedApps.IsPackagedAppId(appUserModelId))
            {
                continue;
            }

            var name = item.GetDisplayName(ShellNative.SIGDN_NORMALDISPLAY, out var namePointer) >= 0 ? ShellNative.TakeString(namePointer) : null;
            if (PackagedApps.ToEntry(name, appUserModelId) is { } entry)
            {
                apps.Add(entry);
            }
        }

        return apps;
    }

    private sealed class COMExceptionWithCode(int hr, string message) : System.Runtime.InteropServices.COMException(message, hr);
}
