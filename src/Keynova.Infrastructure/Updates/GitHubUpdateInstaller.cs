using System.Buffers;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Keynova.Application.Updates;
using Keynova.Platform.Abstractions;

namespace Keynova.Infrastructure.Updates;

/// <summary>The release file that replaces this copy of Keynova, by how it was installed.</summary>
public enum UpdatePackage
{
    WindowsSetup,
    AppImage,
    Deb,
    Rpm,
    MacDiskImage,
}

/// <summary>How this copy was installed: the package that updates it, the CPU it runs on and what gets replaced.</summary>
/// <param name="InstallPath">The install folder (Windows), the .AppImage file, /opt/keynova or the Keynova.app bundle.</param>
public sealed record UpdateTarget(UpdatePackage Package, string Architecture, string InstallPath)
{
    public const string LinuxInstallDirectory = "/opt/keynova";
    public const string DpkgFileList = "/var/lib/dpkg/info/keynova.list";
    public const string RpmProgram = "/usr/bin/rpm";

    /// <summary>The asset name the release workflow gives this package (tools/Keynova.Packaging/Release.cs).</summary>
    public string AssetName(string version)
    {
        var rpmArchitecture = Architecture == "x64" ? "x86_64" : "aarch64";
        return Package switch
        {
            UpdatePackage.WindowsSetup => $"keynova-{version}-win-{Architecture}-setup.exe",
            UpdatePackage.AppImage => $"keynova-{version}-{rpmArchitecture}.AppImage",
            UpdatePackage.Deb => $"keynova_{version}_{(Architecture == "x64" ? "amd64" : "arm64")}.deb",
            UpdatePackage.Rpm => $"keynova-{version}-1.{rpmArchitecture}.rpm",
            _ => $"keynova-{version}-macos-{Architecture}.dmg",
        };
    }

    /// <summary>This process's install, or null for a portable zip, a development build or an unknown layout.</summary>
    public static UpdateTarget? DetectCurrent()
    {
        var os = OperatingSystem.IsWindows() ? OSPlatform.Windows
            : OperatingSystem.IsLinux() ? OSPlatform.Linux
            : OperatingSystem.IsMacOS() ? OSPlatform.OSX
            : OSPlatform.Create("other");
        return Detect(os, RuntimeInformation.ProcessArchitecture, AppContext.BaseDirectory, Environment.GetEnvironmentVariable, File.Exists);
    }

    /// <summary>Reads the install from where the program runs; costs at most two file checks.</summary>
    public static UpdateTarget? Detect(OSPlatform os, System.Runtime.InteropServices.Architecture processArchitecture, string baseDirectory, Func<string, string?> environment, Func<string, bool> fileExists)
    {
        var architecture = processArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            _ => null,
        };
        if (architecture is null)
        {
            return null;
        }

        var directory = baseDirectory.TrimEnd('/', '\\');
        if (os == OSPlatform.Windows)
        {
            // The setup leaves its uninstaller next to the program; the portable zip has none.
            return fileExists(directory + "\\unins000.exe") ? new UpdateTarget(UpdatePackage.WindowsSetup, architecture, directory) : null;
        }

        if (os == OSPlatform.Linux)
        {
            if (environment("APPIMAGE") is { Length: > 0 } appImage)
            {
                return new UpdateTarget(UpdatePackage.AppImage, architecture, appImage);
            }

            if (directory != LinuxInstallDirectory)
            {
                return null;
            }

            return fileExists(DpkgFileList) ? new UpdateTarget(UpdatePackage.Deb, architecture, directory)
                : fileExists(RpmProgram) ? new UpdateTarget(UpdatePackage.Rpm, architecture, directory)
                : null;
        }

        if (os == OSPlatform.OSX)
        {
            const string executableFolder = "/Contents/MacOS";
            if (directory.EndsWith(executableFolder, StringComparison.Ordinal))
            {
                var bundle = directory[..^executableFolder.Length];
                if (bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    return new UpdateTarget(UpdatePackage.MacDiskImage, architecture, bundle);
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Downloads the release file for this install from GitHub, checks it against the release's signed SHA256SUMS.txt and
/// starts installing it: the silent setup on Windows, the replaced AppImage, the package through pkexec on Linux, or the app
/// copied from the disk image on macOS. Keynova restarts on the new version after it quits.
/// </summary>
public sealed class GitHubUpdateInstaller : IUpdateInstaller, IDisposable
{
    public const string DownloadBase = "https://github.com/IgorBabayan/keynova/releases/download";
    public const string ChecksumsFile = "SHA256SUMS.txt";
    public const string SignatureFile = ChecksumsFile + ".sig";

    /// <summary>Waits for Keynova ($1) to exit, then starts the new version ($2).</summary>
    public const string RelaunchScript = "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; exec \"$2\"";

    /// <summary>Waits for Keynova ($1) to exit, removes the previous bundle ($3) and opens the new one ($2).</summary>
    public const string MacRelaunchScript = "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; rm -rf \"$3\"; exec open \"$2\"";

    private const int BufferSize = 128 * 1024;
    private static readonly TimeSpan PackageTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(2);

    private readonly HttpMessageHandler? _handler;
    private readonly IProcessRunner _runner;
    private readonly Lazy<UpdateTarget?> _target;
    private readonly string _downloads;
    private readonly int _processId;
    private readonly string? _publicKey;
    private readonly Lock _gate = new();
    private HttpClient? _client;

    public GitHubUpdateInstaller()
        : this(null, null, null, null)
    {
    }

    /// <param name="target">The install to update; detected from this process when null.</param>
    /// <param name="publicKey">The key updates must be signed with; the one built into this build when null.</param>
    public GitHubUpdateInstaller(HttpMessageHandler? handler, IProcessRunner? runner, UpdateTarget? target, string? downloadDirectory, int? processId = null, string? publicKey = null)
    {
        _handler = handler;
        _runner = runner ?? new ProcessRunner();
        _target = target is null ? new Lazy<UpdateTarget?>(UpdateTarget.DetectCurrent) : new Lazy<UpdateTarget?>(target);
        _downloads = downloadDirectory ?? Path.Combine(Path.GetTempPath(), "keynova-update");
        _processId = processId ?? Environment.ProcessId;
        _publicKey = publicKey ?? UpdateSignature.BuiltInPublicKey;
    }

    public bool CanInstall => _target.Value is not null;

    /// <summary>Created on the first install; release files redirect to GitHub's file host, so redirects are followed.</summary>
    private HttpClient Client
    {
        get
        {
            lock (_gate)
            {
                if (_client is null)
                {
                    _client = _handler is null
                        ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, AutomaticDecompression = System.Net.DecompressionMethods.None })
                        : new HttpClient(_handler, disposeHandler: false);
                    _client.Timeout = Timeout.InfiniteTimeSpan;
                    _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Keynova", AppVersion.Parse(AppVersion.Current)?.ToString() ?? "0"));
                }

                return _client;
            }
        }
    }

    public static Uri AssetUri(string version, string asset) =>
        new($"{DownloadBase}/v{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(asset)}");

    public async Task<UpdateInstallResult> InstallAsync(string version, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (_target.Value is not { } target)
        {
            return new UpdateInstallResult(false, UpdateService.CanNotInstallMessage);
        }

        if (AppVersion.Parse(version) is null)
        {
            return new UpdateInstallResult(false, $"\"{version}\" isn't a version that can be installed.");
        }

        if (_publicKey is null)
        {
            return new UpdateInstallResult(false, "This build of Keynova has no update key, so it can't check updates. Please install the new version from GitHub.");
        }

        var asset = target.AssetName(version);
        byte[] checksums;
        using (var sums = await GetAsync(AssetUri(version, ChecksumsFile), cancellationToken).ConfigureAwait(false))
        {
            if (!sums.IsSuccessStatusCode)
            {
                return new UpdateInstallResult(false, $"Couldn't download the checksums of Keynova {version} (GitHub answered {(int)sums.StatusCode}).");
            }

            checksums = await sums.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        using (var signature = await GetAsync(AssetUri(version, SignatureFile), cancellationToken).ConfigureAwait(false))
        {
            if (!signature.IsSuccessStatusCode)
            {
                return new UpdateInstallResult(false, $"Couldn't download the signature of Keynova {version} (GitHub answered {(int)signature.StatusCode}).");
            }

            var signatureBytes = await signature.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!UpdateSignature.Verify(checksums, signatureBytes, _publicKey))
            {
                return new UpdateInstallResult(false, $"The signature of Keynova {version} isn't valid, so it wasn't installed.");
            }
        }

        var expected = FindChecksum(Encoding.UTF8.GetString(checksums), asset);
        if (expected is null)
        {
            return new UpdateInstallResult(false, $"Keynova {version} has no checksum for {asset}.");
        }

        Directory.CreateDirectory(_downloads);
        ClearOldDownloads(_downloads, asset);
        var file = Path.Combine(_downloads, asset);
        var (actual, error) = await DownloadAsync(AssetUri(version, asset), file, progress, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return new UpdateInstallResult(false, error);
        }

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(file);
            return new UpdateInstallResult(false, $"The download of Keynova {version} is damaged (its checksum doesn't match). Please try again.");
        }

        return await Task.Run(() => Apply(target, version, file), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The hash of <paramref name="asset"/> in a sha256sum listing ("hash  name" or "hash *name").</summary>
    public static string? FindChecksum(string sums, string asset)
    {
        foreach (var line in sums.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            var space = trimmed.IndexOf(' ');
            if (space != 64)
            {
                continue;
            }

            var name = trimmed[space..].TrimStart(' ').TrimStart('*');
            if (name.Equals(asset, StringComparison.Ordinal) && !trimmed[..space].ContainsAnyExcept(HexDigits))
            {
                return trimmed[..space].ToString();
            }
        }

        return null;
    }

    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    private Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancellationToken) =>
        Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    /// <summary>Streams the file to disk and hashes it on the way, so it is read only once.</summary>
    /// <returns>The SHA-256 of the file, or the reason the download failed.</returns>
    private async Task<(string? Hash, string? Error)> DownloadAsync(Uri uri, string file, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (null, $"Couldn't download {Path.GetFileName(file)} (GitHub answered {(int)response.StatusCode}).");
        }

        var total = response.Content.Headers.ContentLength ?? -1;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var completed = false;
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (total > 0)
                {
                    target.SetLength(total);
                }

                long written = 0;
                var reported = -1;
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    written += read;
                    if (total > 0 && progress is not null)
                    {
                        var percent = (int)Math.Min(100, written * 100 / total);
                        if (percent != reported)
                        {
                            reported = percent;
                            progress.Report(percent);
                        }
                    }
                }

                target.SetLength(written);
            }

            completed = true;
            return (Convert.ToHexStringLower(hash.GetHashAndReset()), null);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (!completed)
            {
                TryDelete(file);
            }
        }
    }

    private UpdateInstallResult Apply(UpdateTarget target, string version, string file)
    {
        var started = $"Installing Keynova {version}. Keynova restarts when it's done.";
        try
        {
            switch (target.Package)
            {
                case UpdatePackage.WindowsSetup:
                    // Per-user setup: no elevation. It closes what is still running and starts the new version (/LAUNCH=1).
                    _runner.Start(file, ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/LAUNCH=1"], null);
                    return new UpdateInstallResult(true, started);

                case UpdatePackage.AppImage:
                    ReplaceAppImage(file, target.InstallPath);
                    Relaunch(target.InstallPath);
                    return new UpdateInstallResult(true, started);

                case UpdatePackage.Deb:
                case UpdatePackage.Rpm:
                    string[] command = target.Package == UpdatePackage.Deb
                        ? ["apt-get", "install", "-y", "--allow-downgrades", file]
                        : ["rpm", "-U", "--replacepkgs", file];
                    var (exitCode, output) = _runner.Run("pkexec", command, PackageTimeout);
                    if (exitCode != 0)
                    {
                        return new UpdateInstallResult(false, exitCode is 126 or 127
                            ? "The update needs your password to install, and it wasn't given."
                            : $"The package manager couldn't install the update: {LastLine(output)}");
                    }

                    TryDelete(file);
                    // A Linux path: joined with '/' whatever the OS the code runs on (Path.Combine uses '\\' on Windows).
                    Relaunch(target.InstallPath.TrimEnd('/') + "/keynova");
                    return new UpdateInstallResult(true, started);

                default:
                    return InstallFromDiskImage(target.InstallPath, file, started);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new UpdateInstallResult(false, $"Couldn't install the update: {ex.Message}");
        }
    }

    /// <summary>Next to the old file first, so the final rename is atomic and a failed copy leaves the old one working.</summary>
    private static void ReplaceAppImage(string downloaded, string appImage)
    {
        var staged = appImage + ".update";
        File.Copy(downloaded, staged, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(staged, File.GetUnixFileMode(appImage) | UnixFileMode.UserExecute);
        }

        File.Move(staged, appImage, overwrite: true);
        TryDelete(downloaded);
    }

    private UpdateInstallResult InstallFromDiskImage(string bundle, string diskImage, string started)
    {
        var mount = Path.Combine(_downloads, "mount");
        var fresh = bundle + ".update";
        var previous = bundle + ".previous";
        Directory.CreateDirectory(mount);
        var (attached, attachOutput) = _runner.Run("hdiutil", ["attach", "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount, diskImage], ToolTimeout);
        if (attached != 0)
        {
            return new UpdateInstallResult(false, $"Couldn't open the disk image: {LastLine(attachOutput)}");
        }

        try
        {
            DeleteDirectory(fresh);
            var (copied, copyOutput) = _runner.Run("ditto", [Path.Combine(mount, "Keynova.app"), fresh], ToolTimeout);
            if (copied != 0 || !Directory.Exists(fresh))
            {
                DeleteDirectory(fresh);
                return new UpdateInstallResult(false, $"Couldn't copy the new version: {LastLine(copyOutput)}");
            }
        }
        finally
        {
            _runner.Run("hdiutil", ["detach", mount, "-quiet"], ToolTimeout);
        }

        // The running app keeps its files open; it is moved aside, not deleted, and removed after it quits.
        DeleteDirectory(previous);
        Directory.Move(bundle, previous);
        Directory.Move(fresh, bundle);
        TryDelete(diskImage);
        _runner.Start("/bin/sh", ["-c", MacRelaunchScript, "keynova-update", _processId.ToString(System.Globalization.CultureInfo.InvariantCulture), bundle, previous], null);
        return new UpdateInstallResult(true, started);
    }

    /// <summary>Starts the new version once this process has exited (a second instance would hand over to this one).</summary>
    private void Relaunch(string program) =>
        _runner.Start("/bin/sh", ["-c", RelaunchScript, "keynova-update", _processId.ToString(System.Globalization.CultureInfo.InvariantCulture), program], null);

    private static string LastLine(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "no details." : lines[^1];
    }

    /// <summary>Earlier downloads (other versions, other packages) are not kept.</summary>
    private static void ClearOldDownloads(string directory, string keep)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            if (!string.Equals(Path.GetFileName(file), keep, StringComparison.Ordinal))
            {
                TryDelete(file);
            }
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Couldn't delete {file}: {ex.Message}");
        }
    }

    private static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _client?.Dispose();
            _client = null;
        }
    }
}
