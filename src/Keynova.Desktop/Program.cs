using Avalonia;
using Avalonia.Threading;
using Keynova.Application;
using Keynova.Application.Catalog;
using Keynova.Application.Instance;
using Keynova.Extensions.BuiltIn;
using Keynova.Extensions.Hosting;
using Keynova.Infrastructure;
using Keynova.Infrastructure.Instance;
using Keynova.Infrastructure.Logging;
using Keynova.Platform.Abstractions;
using Keynova.Presentation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace Keynova.Desktop;

internal static class Program
{
    internal const int ExitOk = 0;
    internal const int ExitFailed = 1;
    internal const int ExitUsage = 2;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            ConsoleAttachment.AttachToParentIfAny();
        }

        if (!CommandLine.TryParse(args, out var request, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(CommandLine.Usage);
            return ExitUsage;
        }

        if (request.Action == InstanceAction.Help)
        {
            Console.WriteLine(CommandLine.Usage);
            return ExitOk;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var paths = AppPaths.CreateDefault();
        Log.Logger = LoggingSetup.CreateLogger(paths);
        try
        {
            using var loggerFactory = new SerilogLoggerFactory(Log.Logger);
            var endpoint = InstanceEndpoint.For(paths);
            var instance = AcquireOrForward(endpoint, request, loggerFactory.CreateLogger("Keynova.Instance"), out var forwardedExitCode);
            if (instance is null)
            {
                return forwardedExitCode;
            }

            return RunPrimary(args, paths, instance, request, started);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Keynova terminated unexpectedly");
            return ExitFailed;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // A launcher lives in the menu bar, not the Dock (ignored on other systems).
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .WithInterFont()
            .LogToTrace();

    internal static IHost BuildHost(string[] args, AppPaths paths, ISingleInstanceService? instance = null)
    {
        // The empty builder skips appsettings/env-var configuration providers: faster cold start.
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ApplicationName = "Keynova",
        });

        builder.Services.AddSerilog();
        if (instance is not null)
        {
            builder.Services.AddSingleton(instance);
        }

        builder.Services
            .AddKeynovaInfrastructure(paths)
            .AddKeynovaApplication()
            .AddKeynovaBuiltInCommands()
            .AddKeynovaPlatform()
            .AddKeynovaExtensions(_ => ExtensionDirectories.For(paths.DataDirectory))
            .AddKeynovaPresentation();
        return builder.Build();
    }

    /// <summary>
    /// Returns the primary instance, or null after forwarding <paramref name="request"/> to the running one.
    /// If the running instance is shutting down, takes over as primary.
    /// </summary>
    private static SingleInstanceService? AcquireOrForward(InstanceEndpoint endpoint, InstanceRequest request, Microsoft.Extensions.Logging.ILogger logger, out int exitCode)
    {
        exitCode = ExitOk;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var instance = SingleInstanceService.Acquire(endpoint, logger);
            if (instance.IsPrimary)
            {
                return instance;
            }

            instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
            try
            {
                var reply = SingleInstanceService.SendAsync(endpoint, request, ConnectTimeout).GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(reply.Message))
                {
                    (reply.Ok ? Console.Out : Console.Error).WriteLine(reply.Message);
                }

                exitCode = reply.Ok ? ExitOk : ExitFailed;
                return null;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not reach the running Keynova (attempt {Attempt})", attempt + 1);
                Thread.Sleep(300);
            }
        }

        Console.Error.WriteLine("Keynova appears to be running but is not responding.");
        exitCode = ExitFailed;
        return null;
    }

    private static int RunPrimary(string[] args, AppPaths paths, SingleInstanceService instance, InstanceRequest request, long started)
    {
        try
        {
            if (request.Action == InstanceAction.Quit)
            {
                Console.WriteLine("Keynova is not running.");
                return ExitOk;
            }

            RegisterGlobalExceptionHandlers();
            using var host = BuildHost(args, paths, instance);
            host.Start();
            var services = host.Services;
            LogCapabilities(services);

            // Storage and discovery run on the thread pool while Avalonia initialises. Task.Run matters: opening
            // SQLite is largely synchronous and must not hold up the startup thread.
            _ = Task.Run(() => StartIndexingAsync(services.GetRequiredService<Keynova.Infrastructure.Storage.KeynovaDatabase>(), services.GetRequiredService<ApplicationCatalog>()));

            App.Services = services;
            App.InitialRequest = request;
            Log.Information("Host ready in {Elapsed:F0} ms", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);

            Log.Information("Shutting down");
            host.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            return ExitOk;
        }
        finally
        {
            // Stop accepting requests and release the lock before the process exits.
            instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static async Task StartIndexingAsync(Keynova.Infrastructure.Storage.KeynovaDatabase database, ApplicationCatalog catalog)
    {
        // Discovery and storage start together. Whichever finishes first fills the index: last session's
        // applications from the cache, or the fresh discovery that replaces them (a cache arriving after a
        // discovery is ignored by the catalog).
        var discovery = Task.Run(async () =>
        {
            try
            {
                await catalog.RefreshAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Initial application indexing failed");
            }
        });

        try
        {
            await database.InitializeAsync().ConfigureAwait(false);
            await catalog.LoadCachedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Local storage is unavailable; continuing without usage history and aliases");
        }

        await discovery.ConfigureAwait(false);
    }

    private static void LogCapabilities(IServiceProvider services)
    {
        var capabilities = services.GetRequiredService<IPlatformCapabilityService>();
        var logger = services.GetRequiredService<ILogger<App>>();
        foreach (var capability in capabilities.GetCapabilities())
        {
            logger.LogInformation("{Platform} capability {Name}: {Status} {Detail}", capabilities.PlatformName, capability.Name, capability.Status, capability.Detail ?? string.Empty);
        }
    }

    /// <summary>Centralised handling: everything unexpected is logged; UI-thread errors do not kill the background process.</summary>
    private static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "Unhandled UI exception");
            e.Handled = true;
        };
    }
}
