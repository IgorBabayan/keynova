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

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>Longer than a quitting Keynova can live (<see cref="ShutdownWatchdog.DefaultLimit"/>) and than a cold start takes.</summary>
    private static readonly TimeSpan TakeOverTimeout = TimeSpan.FromSeconds(15);

    [STAThread]
    public static int Main(string[] args)
    {
        // The administrator helper and its setup run before anything else loads.
        if (OperatingSystem.IsWindows() && Keynova.Platform.Windows.AdminShortcutHost.TryRun(args, out var helperExitCode))
        {
            return helperExitCode;
        }

        if (WarmUp.IsRequested(args))
        {
            return RunWarmUp();
        }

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

    private static int RunWarmUp()
    {
        Log.Logger = LoggingSetup.CreateLogger(AppPaths.CreateDefault());
        var result = WarmUp.Run();
        Log.Information(
            "Warm-up {Outcome}: {Files} program files in {Elapsed:F0} ms ({Failed} not loaded); slowest: {Slowest}",
            result.Completed ? "finished" : "stopped at its limit",
            result.Files,
            result.Elapsed.TotalMilliseconds,
            result.Failed,
            string.Join(", ", result.Slowest.Select(f => $"{f.Name} {f.Elapsed.TotalMilliseconds:F0} ms")));
        if (!result.Completed)
        {
            // A regular exit could wait for the file that is still loading, and the setup waits for this process.
            EndNow();
        }

        Log.CloseAndFlush();
        return ExitOk;
    }

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    internal static IHost BuildHost(string[] args, AppPaths paths, ISingleInstanceService? instance = null, ShutdownWatchdog? watchdog = null)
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

        if (watchdog is not null)
        {
            builder.Services.AddSingleton(watchdog);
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
    /// While the running instance is starting or shutting down it can't be reached: this waits until it can, or takes
    /// over as primary once it is gone.
    /// </summary>
    private static SingleInstanceService? AcquireOrForward(InstanceEndpoint endpoint, InstanceRequest request, Microsoft.Extensions.Logging.ILogger logger, out int exitCode)
    {
        exitCode = ExitOk;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        Exception? failure;
        do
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
                failure = ex;
                Thread.Sleep(RetryDelay);
            }
        }
        while (System.Diagnostics.Stopwatch.GetElapsedTime(started) < TakeOverTimeout);

        logger.LogError(failure, "The running Keynova is not responding; {Action} was given up", request.Action);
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
            var watchdog = new ShutdownWatchdog(ShutdownWatchdog.DefaultLimit, EndStuckShutdown);

            // The host and Avalonia's platform start-up don't depend on each other: the host is built and started on
            // a worker thread while Avalonia starts here. App waits for it when the framework is ready, the first
            // moment it needs services. (Dispatcher.UIThread was created on this thread just above.)
            var hostStarting = Task.Run(() => StartHost(args, paths, instance, watchdog, started));
            App.ServicesStarting = ServicesOf(hostStarting);
            App.InitialRequest = request;
            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
            }
            finally
            {
                // Also reached without IAppLifetime, as when Windows signs the user out.
                watchdog.Arm();
                instance.StopAccepting();
                StopHost(hostStarting);
            }

            return ExitOk;
        }
        finally
        {
            // Stop accepting requests and release the lock before the process exits.
            instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static IHost StartHost(string[] args, AppPaths paths, SingleInstanceService instance, ShutdownWatchdog watchdog, long started)
    {
        var host = BuildHost(args, paths, instance, watchdog);
        try
        {
            host.Start();
        }
        catch
        {
            host.Dispose();
            throw;
        }

        var services = host.Services;
        LogCapabilities(services);

        // Storage and discovery run on the thread pool while Avalonia initialises. Task.Run matters: opening
        // SQLite is largely synchronous.
        _ = Task.Run(() => StartIndexingAsync(services.GetRequiredService<Keynova.Infrastructure.Storage.KeynovaDatabase>(), services.GetRequiredService<ApplicationCatalog>()));

        // The launcher reads these on the UI thread when it opens; on Linux each read starts a process.
        _ = Task.Run(() => WarmSystemPreferences(services.GetRequiredService<ISystemPreferences>()));

        Log.Information("Host ready in {Elapsed:F0} ms", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return host;
    }

    /// <summary>Ends this process at once, releasing the lock: a regular exit could wait for whatever is stuck.</summary>
    private static void EndStuckShutdown()
    {
        Log.Fatal("Keynova did not finish quitting within {Limit} s; ending the process", ShutdownWatchdog.DefaultLimit.TotalSeconds);
        EndNow();
    }

    private static void EndNow()
    {
        var flush = new Thread(Log.CloseAndFlush) { IsBackground = true, Name = "Keynova log flush" };
        flush.Start();
        flush.Join(TimeSpan.FromMilliseconds(500));
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        self.Kill();
    }

    private static async Task<IServiceProvider> ServicesOf(Task<IHost> host) => (await host.ConfigureAwait(false)).Services;

    /// <summary>Stops and disposes the host once Avalonia has exited (or failed); a host that never started has nothing to stop.</summary>
    private static void StopHost(Task<IHost> hostStarting)
    {
        IHost host;
        try
        {
            host = hostStarting.GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Nothing to stop. App rethrew the same failure when it waited for the services, and Main logs it.
            return;
        }

        using (host)
        {
            Log.Information("Shutting down");
            host.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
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

    private static void WarmSystemPreferences(ISystemPreferences preferences)
    {
        try
        {
            _ = preferences.PrefersReducedMotion;
            _ = preferences.PrefersHighContrast;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the system's motion and contrast preferences");
        }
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
