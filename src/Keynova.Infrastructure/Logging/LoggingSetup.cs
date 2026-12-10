using Serilog;
using Serilog.Events;

namespace Keynova.Infrastructure.Logging;

public static class LoggingSetup
{
    /// <summary>The log level, changed at runtime from Settings → Advanced.</summary>
    public static Serilog.Core.LoggingLevelSwitch Level { get; } = new(LogEventLevel.Information);

    public static LogEventLevel ToSerilog(Keynova.Application.Settings.LoggingLevel level) => level switch
    {
        Keynova.Application.Settings.LoggingLevel.Warnings => LogEventLevel.Warning,
        Keynova.Application.Settings.LoggingLevel.Detailed => LogEventLevel.Debug,
        _ => LogEventLevel.Information,
    };

    /// <summary>Buffered rolling file log; nothing leaves the machine.</summary>
    public static Serilog.Core.Logger CreateLogger(AppPaths paths, LogEventLevel minimumLevel = LogEventLevel.Information)
    {
        Level.MinimumLevel = minimumLevel;
        return new LoggerConfiguration()
            .MinimumLevel.ControlledBy(Level)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(paths.LogDirectory, "keynova-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(2),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}

/// <summary>Keeps the log level in step with the settings.</summary>
public sealed class LogLevelSync(Keynova.Application.Settings.ISettingsService settings) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Apply(settings.Current);
        settings.Changed += OnChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= OnChanged;
        return Task.CompletedTask;
    }

    private void OnChanged(object? sender, Keynova.Application.Settings.KeynovaSettings value) => Apply(value);

    private static void Apply(Keynova.Application.Settings.KeynovaSettings value) =>
        LoggingSetup.Level.MinimumLevel = LoggingSetup.ToSerilog(value.Diagnostics.LogLevel);
}
