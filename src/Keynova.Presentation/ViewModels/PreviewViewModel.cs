using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Preview;
using Keynova.Extensions.Abstractions;
using Keynova.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation.ViewModels;

/// <summary>
/// The pane beside the results for the selected file: the start of its text, the picture, or what a folder holds.
/// Everything is read off the UI thread, after a short pause so holding an arrow key reads nothing on the way.
/// </summary>
public sealed partial class PreviewViewModel(IUiDispatcher ui, ILogger logger) : ObservableObject
{
    private CancellationTokenSource? _cts;
    private string? _path;

    /// <summary>How long a row must stay selected before its file is read.</summary>
    public static TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(60);

    /// <summary>Turns a picture file into something to draw; runs on the thread pool.</summary>
    public Func<FilePreview, CancellationToken, IImage?> DecodeImage { get; set; } = PreviewImages.Decode;

    /// <summary>The file being read, if any (for tests).</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText), nameof(ShowsPlaceholder))]
    public partial string Text { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImage), nameof(ShowsPlaceholder))]
    public partial IImage? Image { get; private set; }

    /// <summary>Degrees clockwise the picture is turned to stand upright.</summary>
    [ObservableProperty]
    public partial int Rotation { get; private set; }

    /// <summary>Under the glyph when there is no content to show: "No preview available", "12 items".</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string IconKey { get; private set; } = "file";

    [ObservableProperty]
    public partial IReadOnlyList<DetailMetadata> Metadata { get; private set; } = [];

    public bool HasText => Text.Length > 0;

    public bool HasImage => Image is not null;

    public bool ShowsPlaceholder => !HasText && !HasImage;

    /// <summary>The file shown or being read.</summary>
    public string? Path => _path;

    /// <summary>Shows <paramref name="path"/>, or closes the pane when it is null. Must be called on the UI thread.</summary>
    public void Show(string? path)
    {
        if (path is null)
        {
            Close();
            return;
        }

        if (IsOpen && string.Equals(path, _path, StringComparison.Ordinal))
        {
            return;
        }

        Cancel();
        _path = path;
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        Title = name.Length == 0 ? path : name;
        IsOpen = true;

        // What is shown stays until the new file has been read: an empty pane between two files would flicker.
        var cts = _cts = new CancellationTokenSource();
        Loading = LoadAsync(path, cts);
    }

    /// <summary>Closes the pane and frees the picture.</summary>
    public void Close()
    {
        Cancel();
        _path = null;
        if (!IsOpen && Image is null)
        {
            return;
        }

        IsOpen = false;
        Apply(null, null);
    }

    private void Cancel()
    {
        if (_cts is { } cts)
        {
            _cts = null;
            cts.Cancel();
        }
    }

    private async Task LoadAsync(string path, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, token).ConfigureAwait(false);
            }

            var (preview, image) = await Task.Run(() => Read(path, token), token).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ReferenceEquals(_cts, cts))
                {
                    Apply(preview, image);
                }
                else
                {
                    (image as IDisposable)?.Dispose();
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Another row was selected, or the pane closed.
        }
    }

    private (FilePreview Preview, IImage? Image) Read(string path, CancellationToken token)
    {
        var preview = FilePreviewReader.Load(path, token);
        if (preview.Kind != FilePreviewKind.Image)
        {
            return (preview, null);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (DecodeImage(preview, token) is { } image)
            {
                return (preview, image);
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            logger.LogDebug(ex, "Decoding {Path} failed", path);
        }

        return (preview with { Kind = FilePreviewKind.None, Message = "This picture can't be shown." }, null);
    }

    private void Apply(FilePreview? preview, IImage? image)
    {
        var previous = Image;
        Rotation = image is null ? 0 : preview?.Image?.Rotation ?? 0;
        Image = image;
        Text = preview is { Kind: FilePreviewKind.Text } ? preview.Text : string.Empty;
        IconKey = preview is { Kind: FilePreviewKind.Folder } ? "folder" : "file";
        Message = preview is null ? string.Empty : preview.Kind switch
        {
            FilePreviewKind.Folder => ItemCount(preview.ItemCount ?? 0),
            FilePreviewKind.None => preview.Message ?? "No preview available",
            _ => string.Empty,
        };
        Metadata = preview is null ? [] : Describe(preview);

        // After the swap, so the pane never draws a freed picture.
        if (!ReferenceEquals(previous, image))
        {
            (previous as IDisposable)?.Dispose();
        }
    }

    private static string ItemCount(int count) => count switch
    {
        0 => "Empty folder",
        1 => "1 item",
        >= FilePreviewReader.MaxFolderItems => string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{FilePreviewReader.MaxFolderItems:N0}+ items"),
        _ => string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{count:N0} items"),
    };

    /// <summary>The details under the preview: size, dimensions, when it changed and where it is.</summary>
    public static IReadOnlyList<DetailMetadata> Describe(FilePreview preview)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var rows = new List<DetailMetadata>(4);
        if (preview.Size is { } size)
        {
            rows.Add(new DetailMetadata("Size", FilePreviewReader.FormatSize(size)));
        }

        if (preview.Image is { } image)
        {
            var (width, height) = image.Upright;
            rows.Add(new DetailMetadata("Dimensions", string.Create(culture, $"{width} × {height}")));
        }

        if (preview.Modified is { } modified)
        {
            rows.Add(new DetailMetadata("Modified", modified.ToLocalTime().ToString("g", culture)));
        }

        if (System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(preview.Path)) is { Length: > 0 } parent)
        {
            rows.Add(new DetailMetadata("Where", FilePreviewReader.AbbreviateHome(parent)));
        }

        return rows;
    }

    private void RunOnUi(Action action)
    {
        if (ui.CheckAccess())
        {
            action();
        }
        else
        {
            ui.Post(action);
        }
    }
}

/// <summary>Decodes a picture no larger than the preview pane can show, so a 40-megapixel photo costs neither the time nor the memory of its full size.</summary>
public static class PreviewImages
{
    /// <summary>The longer side of a decoded picture: twice the pane, for sharp edges on dense screens.</summary>
    public const int MaxSide = 640;

    public static IImage? Decode(FilePreview preview, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(preview.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        if (preview.Image is not { } info)
        {
            // An unreadable header: let the decoder decide whether it is a picture at all.
            return new Bitmap(stream);
        }

        if (Math.Max(info.Width, info.Height) <= MaxSide)
        {
            return new Bitmap(stream);
        }

        return info.Width >= info.Height
            ? Bitmap.DecodeToWidth(stream, MaxSide, BitmapInterpolationMode.MediumQuality)
            : Bitmap.DecodeToHeight(stream, MaxSide, BitmapInterpolationMode.MediumQuality);
    }
}
