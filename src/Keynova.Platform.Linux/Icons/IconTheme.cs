using System.Collections.Concurrent;
using System.IO.Compression;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Keynova.Platform.Linux.Icons;

/// <summary>
/// Icon lookup per the freedesktop Icon Theme Specification: the user's theme, the themes it inherits from,
/// then hicolor, then /usr/share/pixmaps. Picks the size closest to the request; PNG and SVG only.
/// </summary>
public sealed class IconTheme
{
    private static readonly string[] Extensions = [".png", ".svg", ".svgz"];

    private readonly IReadOnlyList<string> _baseDirectories;
    private readonly IReadOnlyList<string> _themes;
    private readonly ConcurrentDictionary<string, ThemeIndex?> _indexes = new(StringComparer.Ordinal);

    public IconTheme(string themeName, IReadOnlyList<string> baseDirectories)
    {
        _baseDirectories = baseDirectories;
        var chain = new List<string>();
        AddWithParents(themeName, chain);
        if (!chain.Contains("hicolor"))
        {
            chain.Add("hicolor");
        }

        _themes = chain;
    }

    public IReadOnlyList<string> Themes => _themes;

    /// <summary>$HOME/.icons, XDG_DATA_DIRS/icons and /usr/share/pixmaps, in that order.</summary>
    public static IReadOnlyList<string> DefaultBaseDirectories(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var home = environment("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = environment("XDG_DATA_HOME") is { Length: > 0 } configured ? configured : Path.Combine(home, ".local", "share");
        var dataDirs = (environment("XDG_DATA_DIRS") is { Length: > 0 } dirs ? dirs : "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries);
        return new[] { Path.Combine(home, ".icons"), Path.Combine(dataHome, "icons") }
            .Concat(dataDirs.Select(d => Path.Combine(d, "icons")))
            .Append("/usr/share/pixmaps")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The file for <paramref name="icon"/> (a name or an absolute path) at about <paramref name="size"/> pixels.</summary>
    public string? Find(string? icon, int size)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            return null;
        }

        if (Path.IsPathRooted(icon))
        {
            return File.Exists(icon) && Extensions.Contains(Path.GetExtension(icon).ToLowerInvariant()) ? icon : null;
        }

        foreach (var theme in _themes)
        {
            if (FindInTheme(theme, icon, size) is { } found)
            {
                return found;
            }
        }

        // Unthemed icons directly in a base directory (/usr/share/pixmaps).
        foreach (var directory in _baseDirectories)
        {
            foreach (var extension in Extensions)
            {
                var file = Path.Combine(directory, icon + extension);
                if (File.Exists(file))
                {
                    return file;
                }
            }
        }

        return null;
    }

    private string? FindInTheme(string theme, string icon, int size)
    {
        if (Index(theme) is not { } index)
        {
            return null;
        }

        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var directory in index.Directories)
        {
            var distance = directory.Distance(size);
            if (distance >= bestDistance)
            {
                continue;
            }

            foreach (var root in index.Roots)
            {
                foreach (var extension in Extensions)
                {
                    var file = Path.Combine(root, directory.Path, icon + extension);
                    if (File.Exists(file))
                    {
                        best = file;
                        bestDistance = distance;
                        if (distance == 0)
                        {
                            return best;
                        }

                        goto nextDirectory;
                    }
                }
            }

        nextDirectory:;
        }

        return best;
    }

    private void AddWithParents(string theme, List<string> chain)
    {
        if (chain.Contains(theme) || chain.Count > 16)
        {
            return;
        }

        chain.Add(theme);
        foreach (var parent in Index(theme)?.Inherits ?? [])
        {
            AddWithParents(parent, chain);
        }
    }

    private ThemeIndex? Index(string theme) => _indexes.GetOrAdd(theme, name =>
    {
        var roots = _baseDirectories.Select(d => Path.Combine(d, name)).Where(Directory.Exists).ToArray();
        var indexFile = roots.Select(r => Path.Combine(r, "index.theme")).FirstOrDefault(File.Exists);
        return indexFile is null ? null : ThemeIndex.Parse(File.ReadAllText(indexFile), roots);
    });

    internal sealed record IconDirectory(string Path, int Size, int MinSize, int MaxSize, int Threshold, string Type, int Scale)
    {
        /// <summary>0 when the directory serves <paramref name="size"/>; otherwise how far off it is (spec "DirectorySizeDistance").</summary>
        public int Distance(int size)
        {
            if (Scale != 1)
            {
                return int.MaxValue - 1;
            }

            return Type switch
            {
                "Fixed" => Math.Abs(Size - size),
                "Scalable" => size < MinSize ? MinSize - size : size > MaxSize ? size - MaxSize : 0,
                _ => size < Size - Threshold ? Size - Threshold - size : size > Size + Threshold ? size - Size - Threshold : 0,
            };
        }
    }

    internal sealed record ThemeIndex(IReadOnlyList<string> Roots, IReadOnlyList<string> Inherits, IReadOnlyList<IconDirectory> Directories)
    {
        public static ThemeIndex Parse(string content, IReadOnlyList<string> roots)
        {
            var groups = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            Dictionary<string, string>? current = null;
            foreach (var raw in content.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                if (line[0] == '[' && line[^1] == ']')
                {
                    current = new Dictionary<string, string>(StringComparer.Ordinal);
                    groups.TryAdd(line[1..^1], current);
                }
                else if (current is not null && line.IndexOf('=') is var equals and > 0)
                {
                    current.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
                }
            }

            var theme = groups.GetValueOrDefault("Icon Theme") ?? [];
            static string[] List(string? value) => (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var directories = List(theme.GetValueOrDefault("Directories")).Concat(List(theme.GetValueOrDefault("ScaledDirectories")))
                .Distinct(StringComparer.Ordinal)
                .Where(groups.ContainsKey)
                .Select(name =>
                {
                    var group = groups[name];
                    int Int(string key, int fallback) => int.TryParse(group.GetValueOrDefault(key), out var value) ? value : fallback;
                    var size = Int("Size", 0);
                    return new IconDirectory(name, size, Int("MinSize", size), Int("MaxSize", size), Int("Threshold", 2), group.GetValueOrDefault("Type") ?? "Threshold", Int("Scale", 1));
                })
                .Where(d => d.Size > 0)
                .ToArray();
            return new ThemeIndex(roots, List(theme.GetValueOrDefault("Inherits")), directories);
        }
    }
}

/// <summary>Application icons from the icon theme, decoded to straight-alpha BGRA (PNG via SkiaSharp, SVG via Svg.Skia).</summary>
public sealed class LinuxIconProvider(IProcessRunner? runner = null, ILogger<LinuxIconProvider>? logger = null) : IApplicationIconProvider
{
    private readonly ILogger _logger = logger ?? NullLogger<LinuxIconProvider>.Instance;
    private readonly Lazy<IconTheme> _theme = new(() => new IconTheme(CurrentThemeName(runner ?? new ProcessRunner()), IconTheme.DefaultBaseDirectories()));

    public Task<IconImage?> GetIconAsync(AppEntry entry, int size, CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            var file = _theme.Value.Find(entry.IconPath, size);
            return file is null ? null : Decode(file, size);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Icon for {App} could not be read", entry.DisplayName);
            return null;
        }
    }, cancellationToken);

    /// <summary>Renders <paramref name="file"/> into a <paramref name="size"/>² square, aspect ratio kept and centred.</summary>
    public static IconImage? Decode(string file, int size)
    {
        using var target = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.Transparent);
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is ".svg" or ".svgz")
            {
                using var svg = new Svg.Skia.SKSvg();
                using (var stream = OpenSvg(file, extension))
                {
                    svg.Load(stream);
                }

                if (svg.Picture is not { } picture || picture.CullRect.Width <= 0 || picture.CullRect.Height <= 0)
                {
                    return null;
                }

                var bounds = picture.CullRect;
                var scale = Math.Min(size / bounds.Width, size / bounds.Height);
                canvas.Translate((size - (bounds.Width * scale)) / 2, (size - (bounds.Height * scale)) / 2);
                canvas.Scale(scale);
                canvas.Translate(-bounds.Left, -bounds.Top);
                canvas.DrawPicture(picture);
            }
            else
            {
                using var source = SKBitmap.Decode(file);
                if (source is null || source.Width <= 0 || source.Height <= 0)
                {
                    return null;
                }

                var scale = Math.Min((float)size / source.Width, (float)size / source.Height);
                var width = source.Width * scale;
                var height = source.Height * scale;
                var destination = SKRect.Create((size - width) / 2, (size - height) / 2, width, height);
                using var image = SKImage.FromBitmap(source);
                canvas.DrawImage(image, destination, new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
        }

        // IconImage is straight alpha: let Skia convert while reading the pixels out.
        var pixels = new byte[size * size * 4];
        using var pixmap = target.PeekPixels();
        if (!ReadStraight(pixmap, pixels, size))
        {
            return null;
        }

        return new IconImage(size, size, pixels);
    }

    private static unsafe bool ReadStraight(SKPixmap pixmap, byte[] pixels, int size)
    {
        fixed (byte* destination = pixels)
        {
            return pixmap.ReadPixels(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Unpremul), (nint)destination, size * 4);
        }
    }

    private static Stream OpenSvg(string file, string extension)
    {
        var stream = File.OpenRead(file);
        return extension == ".svgz" ? new GZipStream(stream, CompressionMode.Decompress) : stream;
    }

    /// <summary>GNOME's icon-theme setting, then KDE's kdeglobals, then hicolor.</summary>
    public static string CurrentThemeName(IProcessRunner runner, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        try
        {
            if (PathLookup.Find("gsettings", environment("PATH")) is { } gsettings)
            {
                var (code, output) = runner.Run(gsettings, ["get", "org.gnome.desktop.interface", "icon-theme"], TimeSpan.FromSeconds(2));
                var name = output.Trim().Trim('\'', '"');
                if (code == 0 && name.Length > 0)
                {
                    return name;
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }

        var home = environment("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var kdeglobals = Path.Combine(environment("XDG_CONFIG_HOME") is { Length: > 0 } config ? config : Path.Combine(home, ".config"), "kdeglobals");
        if (File.Exists(kdeglobals))
        {
            var inIcons = false;
            foreach (var line in File.ReadLines(kdeglobals))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('['))
                {
                    inIcons = trimmed == "[Icons]";
                }
                else if (inIcons && trimmed.StartsWith("Theme=", StringComparison.Ordinal))
                {
                    return trimmed["Theme=".Length..];
                }
            }
        }

        return "hicolor";
    }
}
