using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Abstractions;

/// <summary>
/// Opens URLs and paths through the platform's shell: ShellExecute on Windows, xdg-open on Linux and
/// open on macOS (what .NET does for <c>UseShellExecute</c>). Targets are passed as a single file name,
/// never as command text, so nothing typed can be interpreted as a command.
/// </summary>
public sealed class ShellService(ILogger<ShellService>? logger = null) : IShellService
{
    private readonly ILogger _logger = logger ?? NullLogger<ShellService>.Instance;

    public Task<LaunchResult> OpenUrlAsync(Uri url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || url.IsFile || url.IsUnc)
        {
            return Task.FromResult(LaunchResult.Failed("Only web addresses can be opened as links."));
        }

        return Task.Run(() => Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }, url.Host.Length > 0 ? url.Host : url.Scheme), cancellationToken);
    }

    public Task<LaunchResult> OpenPathAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return Task.FromResult(LaunchResult.Failed($"{path} no longer exists."));
        }

        return Task.Run(() => Start(new ProcessStartInfo(path) { UseShellExecute = true }, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path), cancellationToken);
    }

    public Task<LaunchResult> RevealPathAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return Task.FromResult(LaunchResult.Failed($"{path} no longer exists."));
        }

        ProcessStartInfo startInfo;
        if (OperatingSystem.IsWindows())
        {
            // Windows paths cannot contain quotes, so quoting the path is safe.
            startInfo = new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true };
        }
        else if (OperatingSystem.IsMacOS())
        {
            startInfo = new ProcessStartInfo("open") { UseShellExecute = false };
            startInfo.ArgumentList.Add("-R");
            startInfo.ArgumentList.Add(path);
        }
        else
        {
            // There is no common "select this file" call on Linux desktops: open the containing folder.
            var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
            startInfo = new ProcessStartInfo(folder) { UseShellExecute = true };
        }

        return Task.Run(() => Start(startInfo, "the file manager"), cancellationToken);
    }

    private LaunchResult Start(ProcessStartInfo startInfo, string displayName)
    {
        try
        {
            using var process = Process.Start(startInfo);
            return LaunchResult.Success;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            _logger.LogWarning(ex, "Couldn't open {Target}", displayName);
            return LaunchResult.Failed($"Couldn't open {displayName}: {ex.Message}");
        }
    }
}

/// <summary>System information from cross-platform APIs, with hooks for what only the OS knows.</summary>
public class SystemInfoService : ISystemInfoService
{
    public IReadOnlyList<SystemInfoEntry> GetInfo()
    {
        var entries = new List<SystemInfoEntry>
        {
            new("System", "Operating system", RuntimeInformation.OSDescription.Trim()),
            new("System", "Architecture", RuntimeInformation.OSArchitecture.ToString()),
            new("System", "Computer name", Environment.MachineName),
            new("System", "User", Environment.UserName),
            new("System", "Uptime", FormatDuration(TimeSpan.FromMilliseconds(Environment.TickCount64))),
        };

        if (GetProcessorName() is { Length: > 0 } processor)
        {
            entries.Add(new("Hardware", "Processor", processor));
        }

        entries.Add(new("Hardware", "Logical processors", Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)));
        if (GetMemory() is { } memory)
        {
            entries.Add(new("Hardware", "Memory", memory.Available is { } available
                ? $"{FormatBytes(available)} available of {FormatBytes(memory.Total)}"
                : FormatBytes(memory.Total)));
        }

        foreach (var drive in GetDrives())
        {
            entries.Add(new("Storage", drive.Name, $"{FormatBytes(drive.Free)} free of {FormatBytes(drive.Total)}"));
        }

        entries.Add(new("Keynova", ".NET", RuntimeInformation.FrameworkDescription));
        return entries;
    }

    protected virtual string? GetProcessorName()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            foreach (var line in File.ReadLines("/proc/cpuinfo"))
            {
                if (line.StartsWith("model name", StringComparison.Ordinal) && line.IndexOf(':') is var colon and > 0)
                {
                    return line[(colon + 1)..].Trim();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    protected virtual (ulong Total, ulong? Available)? GetMemory()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                ulong? total = null;
                ulong? available = null;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    {
                        total = ParseKilobytes(line);
                    }
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    {
                        available = ParseKilobytes(line);
                    }
                }

                if (total is { } t)
                {
                    return (t, available);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var gc = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return gc > 0 ? ((ulong)gc, null) : null;
    }

    protected virtual IEnumerable<(string Name, ulong Free, ulong Total)> GetDrives()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var drive in DriveInfo.GetDrives())
        {
            (string, ulong, ulong)? item = null;
            try
            {
                // Only real local disks: skip network shares, optical drives and pseudo file systems.
                if (drive.DriveType == DriveType.Fixed && drive.IsReady && drive.TotalSize >= 1L << 30 && seen.Add(drive.Name))
                {
                    item = (drive.Name, (ulong)drive.AvailableFreeSpace, (ulong)drive.TotalSize);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            if (item is { } value)
            {
                yield return value;
            }
        }
    }

    public static string FormatBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    public static string FormatDuration(TimeSpan duration) =>
        duration.TotalDays >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalDays} d {duration.Hours} h {duration.Minutes} min")
            : duration.TotalHours >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{duration.Hours} h {duration.Minutes} min")
                : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, duration.Minutes)} min");

    private static ulong? ParseKilobytes(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kb) ? kb * 1024 : null;
    }
}

/// <summary>Runs a program with separate arguments (never through a shell) and returns its exit code and output.</summary>
public interface IProcessRunner
{
    /// <summary>Starts and forgets (applications).</summary>
    void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory);

    /// <summary>Runs to completion (system tools).</summary>
    (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout);
}

public sealed class ProcessRunner : IProcessRunner
{
    public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        using var process = Process.Start(startInfo);
    }

    /// <summary>How long to wait, after the program has exited, for the last of its output.</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromMilliseconds(250);

    public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{program} did not start.");

        // Both pipes are drained on threads of their own, never the thread pool: callers block here, and at
        // start-up many pool threads can be blocked on the same call (icon preload), so a read that needed a pool
        // thread to finish would stall them all until the pool grew.
        var output = PipeDrain.Start(process.StandardOutput);
        var error = PipeDrain.Start(process.StandardError);
        if (!process.WaitForExit(timeout))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            return (-1, "Timed out.");
        }

        // A program can exit leaving a background child that holds its pipes open; take what was written.
        var grace = TimeSpan.FromTicks(Math.Clamp(
            (long)((deadline - Stopwatch.GetTimestamp()) * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency),
            0,
            OutputGrace.Ticks));
        var text = output.Take(grace) + error.Take(grace);
        return (process.ExitCode, text.Trim());
    }

    /// <summary>Reads a pipe to its end on a dedicated background thread, keeping what has arrived so far.</summary>
    private sealed class PipeDrain
    {
        private readonly StreamReader _reader;
        private readonly System.Text.StringBuilder _text = new();
        private readonly ManualResetEventSlim _done = new();

        private PipeDrain(StreamReader reader) => _reader = reader;

        public static PipeDrain Start(StreamReader reader)
        {
            var drain = new PipeDrain(reader);
            new Thread(drain.Read) { IsBackground = true, Name = "Keynova process output" }.Start();
            return drain;
        }

        /// <summary>The output once the pipe has closed, or after <paramref name="wait"/> whatever has arrived.</summary>
        public string Take(TimeSpan wait)
        {
            _done.Wait(wait);
            lock (_text)
            {
                return _text.ToString();
            }
        }

        private void Read()
        {
            var buffer = new char[1024];
            try
            {
                int read;
                while ((read = _reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    lock (_text)
                    {
                        _text.Append(buffer, 0, read);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The process was disposed or killed: whatever arrived is all there is.
            }
            finally
            {
                _done.Set();
            }
        }
    }
}
