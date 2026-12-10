using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Keynova.Platform.Windows.Native;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>
/// Extracts application icons at the requested pixel size (so they stay crisp at fractional DPI)
/// on one STA background thread, as the shell icon APIs require.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsIconProvider : IApplicationIconProvider, IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly ILogger<WindowsIconProvider> _logger;

    public WindowsIconProvider(ILogger<WindowsIconProvider> logger)
    {
        _logger = logger;
        _thread = new Thread(Run) { IsBackground = true, Name = "Keynova icons", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<IconImage?> GetIconAsync(AppEntry entry, int size, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<IconImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    completion.TrySetResult(Extract(entry, size));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Icon extraction failed for {App}", entry.DisplayName);
                    completion.TrySetResult(null);
                }
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            completion.TrySetCanceled(cancellationToken);
        }

        return completion.Task;
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }

    private void Run()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            work();
        }
    }

    private static IconImage? Extract(AppEntry entry, int size)
    {
        if (entry.Source == ApplicationSource.Store && entry.LaunchTarget.StartsWith(Discovery.PackagedApps.LaunchPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return ExtractPackaged(entry.LaunchTarget, size);
        }

        foreach (var (path, index) in Candidates(entry))
        {
            var icon = ExtractSized(path, index, size);
            if (icon == 0)
            {
                icon = ExtractShell(path);
            }

            if (icon == 0)
            {
                continue;
            }

            try
            {
                if (ToImage(icon) is { } image)
                {
                    return image;
                }
            }
            finally
            {
                DestroyIcon(icon);
            }
        }

        return null;
    }

    private static IEnumerable<(string Path, int Index)> Candidates(AppEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.IconPath) && File.Exists(entry.IconPath))
        {
            yield return (entry.IconPath, entry.IconIndex);
        }

        if (!string.IsNullOrEmpty(entry.ExecutablePath) && File.Exists(entry.ExecutablePath))
        {
            yield return (entry.ExecutablePath, 0);
        }

        yield return (entry.LaunchTarget, 0);
    }

    private static nint ExtractSized(string path, int index, int size)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".ico", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        nint icon = 0;
        uint id = 0;
        var count = PrivateExtractIconsW(path, index, size, size, &icon, &id, 1, 0);
        return count is > 0 and not uint.MaxValue ? icon : 0;
    }

    private static nint ExtractShell(string path)
    {
        var info = default(SHFILEINFOW);
        var result = SHGetFileInfoW(path, 0, ref info, (uint)sizeof(SHFILEINFOW), SHGFI_ICON | SHGFI_LARGEICON);
        return result == 0 ? 0 : info.hIcon;
    }

    /// <summary>Packaged apps have no icon file to read: ask the shell item for its image (this thread is STA).</summary>
    private static IconImage? ExtractPackaged(string launchTarget, int size)
    {
        if (ShellNative.SHCreateItemFromParsingName(launchTarget, 0, ShellNative.IID_IShellItem2, out var item) < 0 || item is not IShellItemImageFactory factory)
        {
            return null;
        }

        if (factory.GetImage(new SIZE { cx = size, cy = size }, ShellNative.SIIGBF_ICONONLY | ShellNative.SIIGBF_BIGGERSIZEOK, out var bitmapHandle) < 0 || bitmapHandle == 0)
        {
            return null;
        }

        try
        {
            BITMAP bitmap;
            if (GetObjectW(bitmapHandle, sizeof(BITMAP), &bitmap) == 0 || bitmap.bmWidth <= 0 || bitmap.bmHeight <= 0)
            {
                return null;
            }

            var pixels = ReadBits(bitmapHandle, bitmap.bmWidth, bitmap.bmHeight);
            return pixels is null ? null : new IconImage(bitmap.bmWidth, bitmap.bmHeight, IconPixels.Unpremultiply(pixels));
        }
        finally
        {
            DeleteObject(bitmapHandle);
        }
    }

    private static IconImage? ToImage(nint icon)
    {
        if (!GetIconInfo(icon, out var info))
        {
            return null;
        }

        try
        {
            if (info.hbmColor == 0)
            {
                return null;
            }

            BITMAP bitmap;
            if (GetObjectW(info.hbmColor, sizeof(BITMAP), &bitmap) == 0 || bitmap.bmWidth <= 0 || bitmap.bmHeight <= 0)
            {
                return null;
            }

            var width = bitmap.bmWidth;
            var height = bitmap.bmHeight;
            var pixels = ReadBits(info.hbmColor, width, height);
            if (pixels is null)
            {
                return null;
            }

            var hasAlpha = false;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            if (!hasAlpha)
            {
                // Legacy icon without an alpha channel: derive transparency from the AND mask.
                var mask = info.hbmMask != 0 ? ReadBits(info.hbmMask, width, height) : null;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i + 3] = mask is not null && mask[i] != 0 ? (byte)0 : (byte)255;
                }
            }

            return new IconImage(width, height, pixels);
        }
        finally
        {
            if (info.hbmColor != 0)
            {
                DeleteObject(info.hbmColor);
            }

            if (info.hbmMask != 0)
            {
                DeleteObject(info.hbmMask);
            }
        }
    }

    private static byte[]? ReadBits(nint bitmapHandle, int width, int height)
    {
        // BITMAPINFOHEADER followed by room for a colour table, which GetDIBits may write.
        var info = stackalloc byte[sizeof(BITMAPINFOHEADER) + 256 * 4];
        var header = (BITMAPINFOHEADER*)info;
        *header = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
        };

        var pixels = new byte[width * height * 4];
        var dc = GetDC(0);
        try
        {
            fixed (byte* bits = pixels)
            {
                return GetDIBits(dc, bitmapHandle, 0, (uint)height, bits, info, DIB_RGB_COLORS) == height ? pixels : null;
            }
        }
        finally
        {
            ReleaseDC(0, dc);
        }
    }
}
