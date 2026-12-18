namespace Keynova.Packaging;

internal static class Files
{
    public const UnixFileMode Executable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    public const UnixFileMode Regular = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>Debug symbols: Native AOT writes them next to the program, and they are larger than the program.</summary>
    public static bool IsSymbols(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".pdb" or ".dbg";

    /// <summary>
    /// Copies a published build without its debug symbols, keeping which files are executable (packages record the
    /// mode of every file).
    /// </summary>
    public static void CopyPublished(string source, string destination)
    {
        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException($"Published build not found: {source}");
        }

        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(f => !IsSymbols(f)))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            File.Copy(file, target, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(target, (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) != 0 ? Executable : Regular);
            }
        }
    }

    public static void Write(string path, string content, bool executable = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Unix line endings and no BOM: these files are read by dpkg, rpm and shells.
        File.WriteAllText(path, content.ReplaceLineEndings("\n"), new System.Text.UTF8Encoding(false));
        MarkExecutable(path, executable);
    }

    public static void MarkExecutable(string path, bool executable = true)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, executable ? Executable : Regular);
        }
    }

    public static void MarkDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, Executable);
        }
    }

    public static long Size(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f))
            .Where(f => f.LinkTarget is null)
            .Sum(f => f.Length);

    /// <summary>A fresh, empty output folder (a stale file from an earlier run must not end up in a package).</summary>
    public static string Fresh(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
        return path;
    }
}
