using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Linux;

/// <summary>
/// Plays the "alarm-clock-elapsed" event of the freedesktop sound naming spec, the sound desktops use for a finished
/// timer or a due alarm. Through libcanberra it follows the user's sound theme and the desktop's "event sounds" switch;
/// without it, the freedesktop theme's file is played with PipeWire or PulseAudio.
/// </summary>
public sealed class LinuxAlertSoundService : IAlertSoundService
{
    public const string SoundId = "alarm-clock-elapsed";

    private static readonly string[] Players = ["pw-play", "paplay"];

    private readonly IProcessRunner _runner;
    private readonly Func<string, string?> _environment;
    private readonly Func<string, bool> _fileExists;
    private readonly Action<Action> _background;
    private readonly ILogger _logger;
    private readonly Lazy<(string Program, string[] Arguments)?> _command;

    /// <param name="background">Runs the work off the caller's thread; defaults to the thread pool.</param>
    public LinuxAlertSoundService(
        IProcessRunner? runner = null,
        Func<string, string?>? environment = null,
        Func<string, bool>? fileExists = null,
        Action<Action>? background = null,
        ILogger<LinuxAlertSoundService>? logger = null)
    {
        _runner = runner ?? new ProcessRunner();
        _environment = environment ?? Environment.GetEnvironmentVariable;
        _fileExists = fileExists ?? File.Exists;
        _background = background ?? (static work => ThreadPool.UnsafeQueueUserWorkItem(static w => w(), work, preferLocal: false));
        _logger = logger ?? NullLogger<LinuxAlertSoundService>.Instance;
        _command = new Lazy<(string, string[])?>(Resolve);
    }

    public bool IsSupported => _command.Value is not null;

    /// <summary>The program that plays the sound and its arguments; null when nothing here can. Looked up once.</summary>
    public (string Program, string[] Arguments)? Command => _command.Value;

    /// <summary>Starting a process forks: it happens on the thread pool, never on the caller's thread.</summary>
    public void Play() => _background(() =>
    {
        if (_command.Value is not { } command)
        {
            return;
        }

        try
        {
            _runner.Start(command.Program, command.Arguments, null);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The alert sound could not be played with {Program}", command.Program);
        }
    });

    private (string, string[])? Resolve()
    {
        var path = _environment("PATH");
        if (PathLookup.Find("canberra-gtk-play", path) is { } canberra)
        {
            return (canberra, ["--id=" + SoundId, "--description=Keynova timer or reminder"]);
        }

        if (SoundFile() is not { } file)
        {
            return null;
        }

        foreach (var player in Players)
        {
            if (PathLookup.Find(player, path) is { } program)
            {
                return (program, [file]);
            }
        }

        return null;
    }

    /// <summary>The freedesktop theme's file, looked up in XDG_DATA_HOME and then XDG_DATA_DIRS.</summary>
    private string? SoundFile()
    {
        var home = _environment("XDG_DATA_HOME") is { Length: > 0 } dataHome
            ? dataHome
            : _environment("HOME") is { Length: > 0 } userHome ? Path.Combine(userHome, ".local", "share") : null;
        var dataDirs = (_environment("XDG_DATA_DIRS") is { Length: > 0 } dirs ? dirs : "/usr/local/share:/usr/share")
            .Split(':', StringSplitOptions.RemoveEmptyEntries);

        foreach (var directory in home is null ? dataDirs : [home, .. dataDirs])
        {
            var file = Path.Combine(directory, "sounds", "freedesktop", "stereo", SoundId + ".oga");
            if (_fileExists(file))
            {
                return file;
            }
        }

        return null;
    }
}
